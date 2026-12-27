using System.Security.Cryptography;
using System.Threading.Channels;
using DeskFerry.Core.Files;
using DeskFerry.Core.Protocol;
using DeskFerry.Core.Session;
using Xunit;

namespace DeskFerry.Core.Tests;

public class FileNameTests
{
    [Theory]
    [InlineData("report.pdf", "report.pdf")]
    [InlineData("हिसाब.xlsx", "हिसाब.xlsx")]
    [InlineData(@"..\..\Windows\evil.exe", "evil.exe")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(@"C:\Users\me\a.txt", "a.txt")]
    [InlineData("a:b.txt", "a_b.txt")] // a second stream of a file
    [InlineData("what?<>|*\".txt", "what______.txt")]
    [InlineData("name. . ", "name")]
    [InlineData("CON", "_CON")]
    [InlineData("com1.txt", "_com1.txt")]
    [InlineData("nul .txt", "_nul .txt")]
    [InlineData("", "file")]
    [InlineData("..", "file")]
    [InlineData("a\u0000b\n.txt", "a_b_.txt")]
    [InlineData("invoice\u202Efdp.exe", "invoicefdp.exe")] // shown as invoiceexe.pdf
    public void Dangerous_names_are_cleaned(string name, string clean)
    {
        Assert.Equal(clean, FileNames.Clean(name));
    }

    [Fact]
    public void A_long_name_keeps_its_ending()
    {
        var clean = FileNames.Clean(new string('x', 400) + ".docx");
        Assert.True(clean.Length <= 150 && clean.EndsWith(".docx"));
    }

    [Theory]
    [InlineData(@"C:\Users\me", true)]
    [InlineData(@"d:\", true)]
    [InlineData(@"\\server\share", false)] // would send our Windows login to that server
    [InlineData(@"\\?\C:\x", false)]
    [InlineData(@"\\.\PhysicalDrive0", false)]
    [InlineData(@"C:x", false)]
    [InlineData(@"C:\a\..\b", false)]
    [InlineData(@"C:\a:stream", false)]
    [InlineData("relative", false)]
    [InlineData("", false)]
    public void Only_plain_local_paths_are_accepted(string path, bool ok)
    {
        Assert.Equal(ok, FileNames.IsLocalPath(path));
    }
}

public class FileTransferTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("deskferry-files-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Side
    {
        public required FileTransfers Files { get; init; }
        public bool IsAllowed { get; set; } = true;
    }

    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    private string MakeFile(string name, int size)
    {
        var path = Path.Combine(Folder("source"), name);
        File.WriteAllBytes(path, RandomNumberGenerator.GetBytes(size));
        return path;
    }

    /// <summary>Two sides; messages travel in order on their own tasks like in a real session.</summary>
    private (Side A, Side B) Connect(Func<SessionMessage, SessionMessage?>? change = null)
    {
        Side a = null!, b = null!;
        var (toA, toB) = (Channel.CreateUnbounded<byte[]>(), Channel.CreateUnbounded<byte[]>());
        a = new Side { Files = new FileTransfers(Folder("received-a"), m => Put(toB, m), () => a.IsAllowed) };
        b = new Side { Files = new FileTransfers(Folder("received-b"), m => Put(toA, m), () => b.IsAllowed) };
        _ = Carry(toA, () => a);
        _ = Carry(toB, () => b);
        return (a, b);

        ValueTask<bool> Put(Channel<byte[]> to, SessionMessage m)
        {
            if ((change is null ? m : change(m)) is { } passed)
                to.Writer.TryWrite(passed.Encode());
            return ValueTask.FromResult(true);
        }

        static async Task Carry(Channel<byte[]> from, Func<Side> side)
        {
            await foreach (var bytes in from.Reader.ReadAllAsync())
                await side().Files.HandleAsync(SessionMessage.Decode(bytes)!);
        }
    }

    private static async Task<Transfer> Until(Side side, Func<Transfer, bool> condition)
    {
        for (var end = DateTime.UtcNow.AddSeconds(15); DateTime.UtcNow < end; await Task.Delay(10))
            if (side.Files.All.FirstOrDefault(condition) is { } found)
                return found;
        throw new TimeoutException(string.Join(", ", side.Files.All.Select(t => $"{t.Name} {t.State} {t.Done}/{t.Size}")));
    }

    private static async Task<(Transfer Sent, Transfer Received)> SendAndAccept(Side a, Side b, string path)
    {
        var sent = a.Files.Send(path);
        var asked = await Until(b, t => t.State == TransferState.Asking);
        await b.Files.AnswerAsync(asked, accept: true);
        return (sent, asked);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(65_500)]
    [InlineData(5_000_000)]
    public async Task A_file_arrives_complete(int size)
    {
        var (a, b) = Connect();
        var path = MakeFile("photo.jpg", size);
        var (sent, received) = await SendAndAccept(a, b, path);
        await Until(a, t => t.State == TransferState.Finished);
        Assert.Equal(TransferState.Finished, received.State);
        Assert.Equal((size, size), (sent.Done, received.Done));
        Assert.Equal(Path.Combine(_root, "received-b", "photo.jpg"), received.SavedAs);
        Assert.Equal(File.ReadAllBytes(path), File.ReadAllBytes(received.SavedAs!));
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "received-b"))); // no leftovers
    }

    [Fact]
    public async Task Nothing_is_written_before_the_answer_and_nothing_after_a_no()
    {
        var (a, b) = Connect();
        a.Files.Send(MakeFile("virus.exe", 100_000));
        var asked = await Until(b, t => t.State == TransferState.Asking);
        await Task.Delay(100);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "received-b")));
        await b.Files.AnswerAsync(asked, accept: false);
        await Until(a, t => t.State == TransferState.Declined);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "received-b")));
    }

    [Fact]
    public async Task An_existing_file_is_never_replaced()
    {
        var (a, b) = Connect();
        File.WriteAllText(Path.Combine(Folder("received-b"), "notes.txt"), "mine");
        await SendAndAccept(a, b, MakeFile("notes.txt", 10));
        var received = await Until(b, t => t.State == TransferState.Finished);
        Assert.Equal("notes (1).txt", Path.GetFileName(received.SavedAs));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(_root, "received-b", "notes.txt")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Either_side_can_cancel_and_no_half_file_stays(bool senderCancels)
    {
        var (a, b) = Connect();
        var (sent, received) = await SendAndAccept(a, b, MakeFile("big.bin", 80_000_000));
        await Until(b, t => t.Done > 0);
        await (senderCancels ? a.Files.CancelAsync(sent) : b.Files.CancelAsync(received));
        await Until(a, t => t.State == TransferState.Cancelled);
        await Until(b, t => t.State == TransferState.Cancelled);
        await Task.Delay(100);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "received-b")));
    }

    /// <summary>The yes comes from the user, the cancel from the network, on different threads.</summary>
    [Fact]
    public async Task A_yes_and_a_cancel_at_the_same_time_leave_nothing_behind()
    {
        var files = new FileTransfers(Folder("r"), _ => ValueTask.FromResult(true), () => true);
        for (uint id = 1; id <= 500; id++)
        {
            await files.HandleAsync(new FileOffer(id, 5, 0, "a.txt", ""));
            var asked = files.All[^1];
            var yes = Task.Run(() => files.AnswerAsync(asked, accept: true));
            await Task.Run(() => files.HandleAsync(new FileCancel(id, BySender: true)));
            await yes;
            Assert.Equal(TransferState.Cancelled, asked.State);
        }

        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "r")));
    }

    [Fact]
    public async Task A_file_that_is_open_in_another_program_can_be_sent()
    {
        var (a, b) = Connect();
        var path = MakeFile("report.docx", 1000);
        using var word = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        await SendAndAccept(a, b, path);
        await Until(a, t => t.State == TransferState.Finished);
    }

    /// <summary>A sleeping disk must not stop the mouse.</summary>
    [Fact]
    public async Task A_slow_folder_does_not_hold_up_other_messages()
    {
        using var disk = new ManualResetEventSlim();
        var listed = new TaskCompletionSource<SessionMessage>();
        var files = new FileTransfers(Folder("r"), m => { listed.TrySetResult(m); return ValueTask.FromResult(true); }, () => true,
            canBrowse: () => { disk.Wait(); return true; });
        var handled = Task.Run(() => files.HandleAsync(new ListFolder(1, "")));
        try
        {
            await handled.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(listed.Task.IsCompleted);
        }
        finally
        {
            disk.Set();
        }

        Assert.IsType<FolderListing>(await listed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Several_files_go_one_after_the_other()
    {
        var (a, b) = Connect();
        for (var i = 0; i < 5; i++)
            a.Files.Send(MakeFile($"{i}.bin", 300_000));
        for (var i = 0; i < 5; i++)
            await b.Files.AnswerAsync(await Until(b, t => t.State == TransferState.Asking), accept: true);
        for (var i = 0; i < 5; i++)
            await Until(b, t => t.Name == $"{i}.bin" && t.State == TransferState.Finished);
        Assert.Equal(5, Directory.GetFiles(Path.Combine(_root, "received-b")).Length);
    }

    [Fact]
    public async Task A_file_that_changed_on_the_way_is_thrown_away()
    {
        var (a, b) = Connect(m =>
        {
            if (m is FilePart part)
                part.Bytes[0] ^= 1;
            return m;
        });
        await SendAndAccept(a, b, MakeFile("x.bin", 1000));
        await Until(a, t => t.State == TransferState.Failed);
        await Until(b, t => t.State == TransferState.Failed);
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "received-b")));
    }

    [Fact]
    public async Task Without_permission_offers_are_refused_and_nothing_can_be_sent()
    {
        var (a, b) = Connect();
        b.IsAllowed = false;
        a.Files.Send(MakeFile("x.bin", 10));
        await Until(a, t => t.State == TransferState.Declined);
        Assert.Empty(b.Files.All);
        Assert.Equal(TransferState.Failed, b.Files.Send(MakeFile("y.bin", 10)).State);
    }

    [Fact]
    public async Task More_data_than_promised_ends_the_session()
    {
        var files = new FileTransfers(Folder("r"), _ => ValueTask.FromResult(true), () => true);
        await files.HandleAsync(new FileOffer(1, 5, 0, "a.txt", ""));
        await files.AnswerAsync(files.All[0], true);
        await Assert.ThrowsAsync<ProtocolException>(() => files.HandleAsync(new FilePart(1, new byte[6])));
        await files.DisposeAsync();
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "r")));
    }

    [Fact]
    public async Task Parts_without_a_yes_are_ignored()
    {
        var files = new FileTransfers(Folder("r"), _ => ValueTask.FromResult(true), () => true);
        await files.HandleAsync(new FileOffer(1, 5, 0, "a.txt", ""));
        await files.HandleAsync(new FilePart(1, new byte[5]));
        await files.HandleAsync(new FileEnd(1, new byte[32]));
        await files.HandleAsync(new FilePart(77, new byte[5]));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "r")));
        Assert.Equal(TransferState.Asking, files.All[0].State);
    }

    [Fact]
    public async Task The_other_pc_cannot_flood_us_with_offers()
    {
        var sent = new List<SessionMessage>();
        var files = new FileTransfers(Folder("r"), m => { sent.Add(m); return ValueTask.FromResult(true); }, () => true);
        for (uint i = 1; i <= 300; i++)
            await files.HandleAsync(new FileOffer(i, 5, 0, "a.txt", ""));
        Assert.Equal(100, files.All.Count);
        Assert.Equal(200, sent.OfType<FileAnswer>().Count(x => !x.Accept));
    }

    [Fact]
    public async Task The_end_of_the_session_removes_half_files()
    {
        var files = new FileTransfers(Folder("r"), _ => ValueTask.FromResult(true), () => true);
        await files.HandleAsync(new FileOffer(1, 500, 0, "a.txt", ""));
        await files.AnswerAsync(files.All[0], true);
        await files.HandleAsync(new FilePart(1, new byte[50]));
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "r")));
        await files.DisposeAsync();
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "r")));
        Assert.Equal(TransferState.Cancelled, files.All[0].State);
    }

    [Fact]
    public async Task A_slow_receiver_never_has_more_than_a_megabyte_on_the_way()
    {
        long sent = 0;
        var files = new FileTransfers(Folder("r"), m => { if (m is FilePart p) Interlocked.Add(ref sent, p.Bytes.Length); return ValueTask.FromResult(true); }, () => true);
        files.Send(MakeFile("big.bin", 10_000_000));
        await files.HandleAsync(new FileAnswer(1, true));
        await Task.Delay(300);
        Assert.InRange(Interlocked.Read(ref sent), 900_000, 1_048_576);
        await files.HandleAsync(new FileProgress(1, 500_000));
        await Task.Delay(300);
        Assert.InRange(Interlocked.Read(ref sent), 1_400_000, 1_600_000);
        await files.DisposeAsync();
    }

    [Fact]
    public void Folders_are_listed_with_sizes_and_folders_first()
    {
        var folder = Folder("browse");
        Directory.CreateDirectory(Path.Combine(folder, "zz"));
        File.WriteAllBytes(Path.Combine(folder, "a.txt"), new byte[7]);
        var list = FolderReader.Read(folder, isLocal: _ => true);
        Assert.Equal(FolderStatus.Ok, list.Status);
        Assert.Equal("zz:True:0 a.txt:False:7", string.Join(" ", list.Entries.Select(e => $"{e.Name}:{e.IsFolder}:{e.Size}")));
        Assert.Equal(FolderStatus.NotFound, FolderReader.Read(Path.Combine(folder, "nothing"), isLocal: _ => true).Status);
        Assert.Equal(FolderStatus.Denied, FolderReader.Read(@"\\server\share").Status);
    }

    [Fact]
    public void A_long_list_is_split_and_put_together_again()
    {
        var entries = Enumerable.Range(0, 5000).Select(i => new FolderEntry($"file number {i} हिंदी.txt", false, i, i)).ToArray();
        var parts = FolderListing.Split(9, FolderStatus.Ok, entries).ToArray();
        Assert.True(parts.Length > 1);
        Assert.True(parts.All(p => p.Encode().Length <= DeskFerry.Core.Security.SecureSession.MaxPlain));
        Assert.True(parts[^1].IsLast && parts.Count(p => p.IsLast) == 1);
        var read = parts.SelectMany(p => ((FolderListing)SessionMessage.Decode(p.Encode())!).Entries).ToArray();
        Assert.Equal(entries, read);
    }

    // Folders of the host. On Linux no path is a "local path", so the parts that need one are tested on Windows.

    [Fact]
    public async Task Without_permission_no_folder_and_no_file_is_shown()
    {
        var sent = Channel.CreateUnbounded<SessionMessage>();
        var host = new FileTransfers(Folder("r"), m => ValueTask.FromResult(sent.Writer.TryWrite(m)), () => true, canBrowse: () => false);
        await host.HandleAsync(new ListFolder(1, ""));
        var listing = Assert.IsType<FolderListing>(await sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        await host.HandleAsync(new GetFile(2, @"C:\Windows\win.ini"));
        await host.HandleAsync(new FileOffer(1, 5, 0, "a.txt", @"C:\Windows"));
        Assert.Equal(FolderStatus.Denied, listing.Status);
        Assert.Empty(listing.Entries);
        Assert.Equal(new GetFileRefused(2), await sent.Reader.ReadAsync());
        Assert.Equal(new FileAnswer(1, false), await sent.Reader.ReadAsync());
        Assert.Empty(host.All);
    }

    [Fact]
    public async Task The_start_list_has_real_folders()
    {
        var sent = Channel.CreateUnbounded<SessionMessage>();
        var host = new FileTransfers(Folder("r"), m => ValueTask.FromResult(sent.Writer.TryWrite(m)), () => true, canBrowse: () => true);
        await host.HandleAsync(new ListFolder(1, ""));
        var listing = Assert.IsType<FolderListing>(await sent.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(listing.IsLast);
        Assert.True(listing.Entries.Length > 0 && listing.Entries.All(e => e.IsFolder && Directory.Exists(e.Name)));
    }

    [Fact]
    public async Task A_refused_file_is_shown_as_declined()
    {
        var controller = new FileTransfers(Folder("r"), _ => ValueTask.FromResult(true), () => true);
        var wanted = await controller.GetAsync(@"C:\Users\me\a.txt", 10);
        Assert.Equal((TransferState.WaitingForThem, "a.txt"), (wanted.State, wanted.Name));
        await controller.HandleAsync(new GetFileRefused(1));
        Assert.Equal(TransferState.Declined, wanted.State);
    }

    [Fact]
    public async Task A_file_that_was_asked_for_is_saved_without_another_question()
    {
        var sent = new List<SessionMessage>();
        var controller = new FileTransfers(Folder("r"), m => { sent.Add(m); return ValueTask.FromResult(true); }, () => true);
        var wanted = await controller.GetAsync(@"C:\Users\me\a.txt", 3);
        await controller.HandleAsync(new FileOffer(1, 3, 1, "other name.exe", ""));
        Assert.Equal(new FileAnswer(1, true), sent[^1]);
        await controller.HandleAsync(new FilePart(1, [1, 2, 3]));
        await controller.HandleAsync(new FileEnd(1, SHA256.HashData([1, 2, 3])));
        Assert.Equal(TransferState.Finished, wanted.State);
        Assert.Equal("a.txt", Path.GetFileName(wanted.SavedAs)); // the name that was asked for

        await controller.HandleAsync(new FileOffer(2, 3, 1, "again.exe", "")); // the same request does not work twice
        Assert.Equal(TransferState.Asking, controller.All[^1].State);
    }

    [Fact]
    public async Task On_an_unattended_pc_files_need_no_yes()
    {
        var sent = Channel.CreateUnbounded<SessionMessage>();
        var host = new FileTransfers(Folder("r"), m => ValueTask.FromResult(sent.Writer.TryWrite(m)), () => true, canBrowse: () => true, isUnattended: true);
        await host.HandleAsync(new FileOffer(1, 5, 0, "a.txt", ""));
        Assert.Equal(new FileAnswer(1, true), await sent.Reader.ReadAsync());
        Assert.Equal(TransferState.Running, host.All[0].State);

        // Without the permission nothing changes.
        var closed = new FileTransfers(Folder("r"), m => ValueTask.FromResult(sent.Writer.TryWrite(m)), () => false, isUnattended: true);
        await closed.HandleAsync(new FileOffer(1, 5, 0, "a.txt", ""));
        Assert.Equal(new FileAnswer(1, false), await sent.Reader.ReadAsync());
        await host.DisposeAsync();
    }
}
