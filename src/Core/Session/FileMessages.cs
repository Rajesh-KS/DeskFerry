using DeskFerry.Core.Files;
using DeskFerry.Core.Protocol;

namespace DeskFerry.Core.Session;

/// <summary>A piece of the copied text in UTF-8.</summary>
public sealed record ClipboardPart(bool IsLast, byte[] Bytes) : SessionMessage
{
    public const byte Kind = 30;
    public const int MaxBytes = Security.SecureSession.MaxPlain - 2;
    public override byte[] Encode() => [Kind, Bit(IsLast), .. Bytes];
}

// Files. Each side numbers the files that it sends. "Sender" is the side that has the file.

/// <param name="Request">The number of the <see cref="GetFile"/> that asked for it, or 0.</param>
/// <param name="Folder">Where to save it, or empty for the usual folder.</param>
public sealed record FileOffer(uint Id, long Size, uint Request, string Name, string Folder) : SessionMessage
{
    public const byte Kind = 40;
    public const int MaxPath = 4000;
    public override byte[] Encode() => [Kind, .. U32(Id), .. PayloadReader.Size(Size), .. U32(Request), .. PayloadReader.ShortText(Name), .. PayloadReader.Text(Folder, MaxPath)];
}

public sealed record FileAnswer(uint Id, bool Accept) : SessionMessage
{
    public const byte Kind = 41;
    public override byte[] Encode() => [Kind, .. U32(Id), Bit(Accept)];
}

public sealed record FilePart(uint Id, byte[] Bytes) : SessionMessage
{
    public const byte Kind = 42;
    public const int MaxBytes = Security.SecureSession.MaxPlain - 5;
    public override byte[] Encode() => [Kind, .. U32(Id), .. Bytes];
}

/// <summary>All parts are sent. The hash is SHA-256 of the whole file.</summary>
public sealed record FileEnd(uint Id, byte[] Hash) : SessionMessage
{
    public const byte Kind = 43;
    public const int HashSize = 32;
    public override byte[] Encode() => [Kind, .. U32(Id), .. Hash];
}

/// <summary>From the receiver: the file is saved, or it was damaged or could not be written.</summary>
public sealed record FileResult(uint Id, bool IsSaved) : SessionMessage
{
    public const byte Kind = 44;
    public override byte[] Encode() => [Kind, .. U32(Id), Bit(IsSaved)];
}

public sealed record FileCancel(uint Id, bool BySender) : SessionMessage
{
    public const byte Kind = 45;
    public override byte[] Encode() => [Kind, .. U32(Id), Bit(BySender)];
}

/// <summary>From the receiver: this much is written. The sender waits for it, so that the screen stays quick.</summary>
public sealed record FileProgress(uint Id, long Received) : SessionMessage
{
    public const byte Kind = 46;
    public override byte[] Encode() => [Kind, .. U32(Id), .. PayloadReader.Size(Received)];
}

// Folders of the host

/// <summary>An empty path asks for the drives and the usual folders.</summary>
public sealed record ListFolder(uint Request, string Path) : SessionMessage
{
    public const byte Kind = 50;
    public override byte[] Encode() => [Kind, .. U32(Request), .. PayloadReader.Text(Path, FileOffer.MaxPath)];
}

public enum FolderStatus : byte { Ok = 1, Denied = 2, NotFound = 3 }

/// <param name="Modified">Seconds since 1970, UTC.</param>
public sealed record FolderEntry(string Name, bool IsFolder, long Size, long Modified);

public sealed record FolderListing(uint Request, FolderStatus Status, bool IsLast, FolderEntry[] Entries) : SessionMessage
{
    public const byte Kind = 51;

    public override byte[] Encode() => [Kind, .. U32(Request), (byte)Status, Bit(IsLast), .. Entries.SelectMany(Write)];

    /// <summary>As many messages as needed.</summary>
    public static IEnumerable<FolderListing> Split(uint request, FolderStatus status, IReadOnlyList<FolderEntry> entries)
    {
        var part = new List<FolderEntry>();
        var bytes = 0;
        foreach (var entry in entries)
        {
            var size = Write(entry).Length;
            if (bytes + size > Security.SecureSession.MaxPlain - 7)
            {
                yield return new FolderListing(request, status, false, [.. part]);
                part.Clear();
                bytes = 0;
            }

            part.Add(entry);
            bytes += size;
        }

        yield return new FolderListing(request, status, true, [.. part]);
    }

    internal static FolderListing Read(ref PayloadReader r)
    {
        var (request, status, isLast) = (r.U32(), r.Code<FolderStatus>(), r.YesNo());
        var entries = new List<FolderEntry>();
        while (!r.IsAtEnd)
        {
            var (isFolder, size, modified) = (r.YesNo(), r.Size(), r.Size());
            entries.Add(new FolderEntry(r.ShortText(), isFolder, size, modified));
        }

        return new FolderListing(request, status, isLast, [.. entries]);
    }

    private static byte[] Write(FolderEntry e) => [Bit(e.IsFolder), .. PayloadReader.Size(e.Size), .. PayloadReader.Size(e.Modified), .. PayloadReader.ShortText(e.Name)];
}

/// <summary>Asks the host for a file. The host's user is asked; then a <see cref="FileOffer"/> or a refusal comes.</summary>
public sealed record GetFile(uint Request, string Path) : SessionMessage
{
    public const byte Kind = 52;
    public override byte[] Encode() => [Kind, .. U32(Request), .. PayloadReader.Text(Path, FileOffer.MaxPath)];
}

public sealed record GetFileRefused(uint Request) : SessionMessage
{
    public const byte Kind = 53;
    public override byte[] Encode() => [Kind, .. U32(Request)];
}
