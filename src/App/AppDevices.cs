using DeskFerry.Core.Session;

namespace DeskFerry.App;

/// <summary>What the app needs from this PC. Tests use pretended ones.</summary>
public sealed record AppDevices(string PcName, Func<IScreenSource> OpenScreen, IPictureCodec Codec, IInput Input);
