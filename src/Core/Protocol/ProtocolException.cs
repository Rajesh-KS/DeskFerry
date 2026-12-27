namespace DeskFerry.Core.Protocol;

/// <summary>The other side sent something that the protocol does not allow. Close the connection.</summary>
public sealed class ProtocolException(string message) : Exception(message);
