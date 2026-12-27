using DeskFerry.Core.Protocol;
using DeskFerry.Core.Session;
using Xunit;

namespace DeskFerry.Core.Tests;

public class ClipboardTests
{
    private readonly FakeClipboard _mine = new();
    private readonly FakeClipboard _theirs = new();
    private bool _isAllowed = true;
    private readonly List<string> _sent = [];
    private readonly ClipboardShare _a;
    private readonly ClipboardShare _b;

    public ClipboardTests()
    {
        ClipboardShare b = null!;
        var a = new ClipboardShare(_mine, async m => { _sent.Add("a"); await b.HandleAsync((ClipboardPart)SessionMessage.Decode(m.Encode())!); return true; }, () => _isAllowed);
        b = new ClipboardShare(_theirs, async m => { _sent.Add("b"); await a.HandleAsync((ClipboardPart)SessionMessage.Decode(m.Encode())!); return true; }, () => true);
        (_a, _b) = (a, b);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("नमस्ते दुनिया 👋")]
    [InlineData("two\r\nlines")]
    public void Copied_text_appears_on_the_other_pc(string text)
    {
        _mine.Copy(text);
        Assert.Equal(text, _theirs.Text);
        Assert.Single(_sent); // and does not come back
    }

    [Fact]
    public void Long_text_arrives_complete()
    {
        var text = string.Concat(Enumerable.Range(0, 60_000).Select(i => $"{i} é "));
        _mine.Copy(text);
        Assert.Equal(text, _theirs.Text);
        Assert.True(_sent.Count > 1);
    }

    [Fact]
    public void Too_long_text_is_not_sent()
    {
        _mine.Copy(new string('x', ClipboardShare.MaxBytes + 1));
        Assert.Null(_theirs.Text);
        Assert.Empty(_sent);
    }

    [Fact]
    public void Both_can_copy_in_turns()
    {
        _mine.Copy("one");
        _theirs.Copy("two");
        Assert.Equal("two", _mine.Text);
        _mine.Copy("one");
        Assert.Equal("one", _theirs.Text);
    }

    [Fact]
    public async Task Without_permission_nothing_goes_in_or_out()
    {
        _isAllowed = false;
        _mine.Copy("secret");
        Assert.Empty(_sent);
        _theirs.Copy("unwanted");
        Assert.Equal("secret", _mine.Text);
        await Task.CompletedTask;
    }

    [Fact]
    public void After_the_session_nothing_is_shared()
    {
        _a.Dispose();
        _mine.Copy("later");
        Assert.Empty(_sent);
    }

    [Fact]
    public async Task Endless_text_ends_the_session()
    {
        await Assert.ThrowsAsync<ProtocolException>(async () =>
        {
            for (var i = 0; i < 100; i++)
                await _b.HandleAsync(new ClipboardPart(false, new byte[ClipboardPart.MaxBytes]));
        });
    }
}
