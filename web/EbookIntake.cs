using Microsoft.Data.Sqlite;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;
using static PanelHaven.Web.LibraryStore;

namespace PanelHaven.Web;

public sealed record EbookFilingRequest(string? Title = null, string? Author = null, string? Category = null, string? Revision = null);
public sealed record EbookFilingPreview(string Source, string Destination, string Revision, string Title, string Author, string Category);

public sealed partial class EbookLibrary
{
    private sealed record Filing(Entry Entry, string Destination, string Hash, long Length, long Ticks,
        ArchiveStat SourceStat, ArchiveSecurity Security, byte[]? Acl, EbookMetadata? Saved, EbookFilingPreview Preview);

    private static FileOperationConflictException Changed() => new("The ebook or filing destination changed. Preview again before processing.");

    private static string FilingComponent(string text)
    {
        var name = new StringBuilder();
        var bytes = 0;
        Span<char> chars = stackalloc char[2];
        foreach (var rune in text.Trim().EnumerateRunes())
        {
            var replace = Rune.IsControl(rune) || rune.IsAscii && "<>:\"/\\|?*".Contains((char)rune.Value);
            bytes += replace ? 1 : rune.Utf8SequenceLength;
            if (bytes > 220) break;
            if (replace) name.Append('_'); else name.Append(chars[..rune.EncodeToUtf16(chars)]);
        }
        var value = name.ToString().Trim(' ', '.');
        if (value.Length == 0) return "_";
        var stem = value.Split('.', 2)[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" || stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '1' and <= '9'
            ? "_" + value : value;
    }

    private static ArchiveStat Stat(int directory, string path)
    {
        if (ArchiveStatx(directory, path, path.Length == 0 ? 0x1000 : 0x100, 0x7ff, out var stat) != 0
            || (stat.Mask & 0x19f) != 0x19f || (stat.Mode & 0xf000) != 0x8000) throw Changed();
        return stat;
    }

    private static bool SameFile(ArchiveStat a, ArchiveStat b) =>
        a.Inode == b.Inode && a.DeviceMajor == b.DeviceMajor && a.DeviceMinor == b.DeviceMinor;

    private static int Fd(SafeFileHandle handle) => handle.DangerousGetHandle().ToInt32();
    private static string Anchor(SafeFileHandle directory) => $"/proc/self/fd/{Fd(directory)}/.";

    private Filing PlanFiling(string id, EbookFilingRequest? request, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) throw new FileOperationConflictException("Safe ebook filing requires Linux filesystem support.");
        if (sorted.Roots.Length == 0) throw new FileOperationConflictException("Configure a sorted ebook library before filing.");
        var entry = Find(incoming, id) ?? throw Changed();

        EnsureSafePath(entry.Root, entry.Path);
        using var directory = OpenDeletionDirectory(entry.Path);
        using var input = OpenDeletionSource(directory, entry.Path);
        var stat = Stat(Fd(input.SafeFileHandle), "");
        var security = ArchiveWritePermissions(entry.Root, entry.Path, preserveInode: true);
        var acl = ReadIntakeNfsAcl(entry.Path);
        var ticks = File.GetLastWriteTimeUtc(input.SafeFileHandle).Ticks;
        var length = input.Length;
        if (length == 0) throw Changed();
        var hash = ArchiveHash(input, token);
        var (title, author, category, _) = entry.Detected.Format == "epub" ? EpubBook.Metadata(entry.Root, entry.Path)
            : (Path.GetFileNameWithoutExtension(entry.Path), "", "", false);
        using var db = new SqliteConnection(connectionString);
        db.Open();
        var saved = ReadMetadata(db, id);
        var review = Reviewed(request?.Title ?? saved?.Title ?? title, request?.Author ?? saved?.Author ?? author,
            request?.Category ?? saved?.Category ?? category);
        var root = sorted.Roots[0];
        EnsureSafePath(root, root);
        var destination = Path.Combine(root, review.Author.Length == 0 ? "" : FilingComponent(review.Author),
            FilingComponent(review.Title) + "." + entry.Detected.Format);
        var folderStamp = IntakeDestinationStamp(root, destination);
        if (FileEntryExists(destination)) throw new FileOperationConflictException("The filing destination already exists. Change the title or author; nothing was replaced.");
        if (Stat(-100, entry.Path).SecurityStamp != stat.SecurityStamp) throw Changed();
        var revision = FileRevision(new { entry.Path, destination, length, ticks, hash, security, folderStamp, saved, review,
            stat.DeviceMajor, stat.DeviceMinor, stat.Inode, stat.ChangeSeconds, stat.ChangeNanoseconds });
        return new(entry, destination, hash, length, ticks, stat, security, acl, saved,
            new(Path.GetRelativePath(entry.Root, entry.Path), Path.GetRelativePath(root, destination), revision, review.Title, review.Author, review.Category));
    }

    public EbookFilingPreview PreviewIntake(string id, EbookFilingRequest? request = null, CancellationToken token = default)
    {
        try { return PlanFiling(id, request, token).Preview; }
        catch (Exception ex) when (Unavailable(ex)) { throw new FileOperationConflictException("Cannot safely inspect the ebook or filing destination. Check mounts, file permissions, and ACL support."); }
    }

    public string ProcessIntake(string id, EbookFilingRequest request, CancellationToken token = default)
    {
        if (string.IsNullOrEmpty(request.Revision)) throw Changed();
        lock (filingGate)
        {
            try
            {
                var plan = PlanFiling(id, request, token);
                if (plan.Preview.Revision != request.Revision) throw Changed();
                token.ThrowIfCancellationRequested();
                var destId = BookId(plan.Destination);
                var filed = false;
                try { FileEbook(id, destId, plan); filed = true; }
                finally
                {
                    lock (gate)
                    {
                        incoming.Catalog.Remove(id);
                        if (!filed) incoming.RefreshAfter = 0;
                        sorted.Catalog.Remove(destId);
                        sorted.RefreshAfter = 0;
                    }
                }
                return destId;
            }
            catch (InvalidDataException) { throw Changed(); }
            catch (Exception ex) when (Unavailable(ex)) { throw new FileOperationConflictException("Filing could not finish safely. Check the source, destination, permissions, and ACLs before retrying."); }
        }
    }

    private void FileEbook(string id, string destId, Filing plan)
    {
        var source = plan.Entry.Path;
        var root = sorted.Roots[0];
        var folder = Path.GetDirectoryName(plan.Destination)!;
        using var sourceDir = OpenDeletionDirectory(source);
        using var input = OpenDeletionSource(sourceDir, source);
        if (Stat(Fd(input.SafeFileHandle), "").SecurityStamp != plan.SourceStat.SecurityStamp) throw Changed();
        if (folder != root)
        {
            using var rootDir = OpenDeletionDirectory(folder);
            if (FileMakeDirectoryAt(Fd(rootDir), Path.GetFileName(folder), 0x1ff) == 0) FlushArchivePath(Anchor(rootDir), true);
            else if (Marshal.GetLastPInvokeError() != 17) throw new IOException("Cannot create the author folder.");
        }
        using var destDir = OpenDeletionDirectory(plan.Destination);
        var stageName = $".panelhaven-{Guid.NewGuid():N}.stage";
        var stage = Path.Combine(Anchor(destDir), stageName);
        var canonicalStage = Path.Combine(folder, stageName);
        var target = Path.Combine(Anchor(destDir), Path.GetFileName(plan.Destination));
        using var output = NewPrivateFile(stage);
        var stageStat = Stat(Fd(output.SafeFileHandle), "");
        try
        {
            if (CopyArchiveBytes(input, output, plan.Length, default) != plan.Length || ArchiveHash(output, default) != plan.Hash) throw Changed();
            ApplyIntakePermissions(output, plan.Security, plan.Acl);
            File.SetLastWriteTimeUtc(output.SafeFileHandle, new DateTime(plan.Ticks, DateTimeKind.Utc));
            output.Flush(true);
            using var db = new SqliteConnection(connectionString);
            db.Open();
            using var transaction = db.BeginTransaction(deferred: false);
            if (ReadMetadata(db, id, transaction) != plan.Saved) throw Changed();
            using var migrate = db.CreateCommand();
            migrate.Transaction = transaction;
            migrate.CommandText = """
                DELETE FROM ebook_metadata WHERE book_id=$src;
                DELETE FROM ebook_positions WHERE book_id=$dest;
                UPDATE ebook_positions SET book_id=$dest WHERE book_id=$src;
                """;
            migrate.Parameters.AddWithValue("$src", id);
            migrate.Parameters.AddWithValue("$dest", destId);
            migrate.ExecuteNonQuery();
            WriteMetadata(db, transaction, destId, plan.Preview.Title, plan.Preview.Author, plan.Preview.Category);
            EnsureSafePath(root, canonicalStage);
            if (Stat(-100, source).SecurityStamp != plan.SourceStat.SecurityStamp || !SameFile(Stat(-100, canonicalStage), stageStat)) throw Changed();
            if (!RenameOrLinkNoReplace(stage, target))
            {
                if (!SameFile(Stat(-100, target), stageStat) || !SameFile(Stat(-100, stage), stageStat)) throw Changed();
                File.Delete(stage);
            }
            FlushArchivePath(Anchor(destDir), true);
            EnsureSafePath(root, plan.Destination);
            using var published = OpenDeletionSource(destDir, target);
            var outputStat = Stat(Fd(published.SafeFileHandle), "");
            if (!SameFile(outputStat, stageStat) || published.Length != plan.Length || ArchiveHash(published, default) != plan.Hash
                || Stat(-100, plan.Destination).SecurityStamp != outputStat.SecurityStamp || Stat(-100, source).SecurityStamp != plan.SourceStat.SecurityStamp) throw Changed();
            transaction.Commit();
            RetireOriginal(sourceDir, source, plan, outputStat);
        }
        finally { if (FileEntryExists(stage) && SameFile(Stat(-100, stage), stageStat)) File.Delete(stage); }
    }

    private void RetireOriginal(SafeFileHandle directory, string source, Filing plan, ArchiveStat outputStat)
    {
        var anchoredSource = Path.Combine(Anchor(directory), Path.GetFileName(source));
        // Claim the name before unlinking: a concurrent delivery can replace it even with its parent pinned.
        var holdName = $".panelhaven-{Guid.NewGuid():N}.hold";
        if (FileMakeDirectoryAt(Fd(directory), holdName, 0x1c0) != 0) throw new IOException("Cannot reserve original for removal.");
        var hold = Path.Combine(Anchor(directory), holdName);
        using var holdDir = OpenDeletionDirectory(Path.Combine(Path.GetDirectoryName(source)!, holdName, "original"));
        var held = Path.Combine(Anchor(holdDir), "original");
        try
        {
            if (Stat(-100, anchoredSource).SecurityStamp != plan.SourceStat.SecurityStamp) throw Changed();
            File.Move(anchoredSource, held, overwrite: true); // private, newly created directory on the original mount
            try
            {
                var stat = Stat(-100, held);
                EnsureSafePath(sorted.Roots[0], plan.Destination);
                using var original = File.OpenRead(held);
                if (!SameFile(stat, plan.SourceStat)
                    || File.GetLastWriteTimeUtc(original.SafeFileHandle).Ticks != plan.Ticks || original.Length != plan.Length || ArchiveHash(original, default) != plan.Hash
                    || Stat(-100, held).SecurityStamp != stat.SecurityStamp || Stat(-100, plan.Destination).SecurityStamp != outputStat.SecurityStamp) throw Changed();
                File.Delete(held);
            }
            catch
            {
                // Never overwrite the next arrival to restore a displaced original. If occupied, retain the hold.
                if (!FileEntryExists(anchoredSource) && !RenameOrLinkNoReplace(held, anchoredSource)) File.Delete(held);
                throw;
            }
        }
        finally
        {
            if (!FileEntryExists(held)) Directory.Delete(hold);
            FlushArchivePath(Anchor(directory), true);
        }
    }
}
