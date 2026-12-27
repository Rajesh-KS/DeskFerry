using System.Text;
using DeskFerry.Core;

namespace DeskFerry.Server;

/// <summary>
/// Remembers which key an ID belongs to: the first one that used it. A text file with one line per ID:
/// <c>ID base64-public-key</c>. Lines are only ever added.
/// </summary>
public sealed class DeviceRegistry : IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<DeviceId, string> _owners = [];
    private readonly FileStream? _file;

    private DeviceRegistry(FileStream? file) => _file = file;

    public int Count { get { lock (_lock) return _owners.Count; } }

    /// <summary>Damaged lines found while opening. They stay in the file but are not used.</summary>
    public int SkippedLines { get; private set; }

    /// <param name="path">Null to keep everything only in memory.</param>
    /// <exception cref="IOException">The file is in use by another server, or cannot be opened.</exception>
    public static DeviceRegistry Open(string? path)
    {
        if (path is null)
            return new DeviceRegistry(null);
        var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 0);
        try
        {
            var registry = new DeviceRegistry(file);
            registry.Load(file);
            return registry;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Null if nobody has the ID yet.</summary>
    public bool? IsOwner(DeviceId id, byte[] publicKey)
    {
        lock (_lock)
            return _owners.TryGetValue(id, out var owner) ? owner == Convert.ToBase64String(publicKey) : null;
    }

    /// <summary>The ID belongs to this key from now on. It is on disk before this returns.</summary>
    /// <exception cref="InvalidOperationException">Another key has it.</exception>
    public void Register(DeviceId id, byte[] publicKey)
    {
        lock (_lock)
        {
            var key = Convert.ToBase64String(publicKey);
            if (_owners.TryGetValue(id, out var owner))
            {
                if (owner != key)
                    throw new InvalidOperationException("Another key has this ID.");
                return;
            }

            if (_file is not null)
            {
                var end = _file.Length;
                try
                {
                    _file.Write(Encoding.ASCII.GetBytes($"{id.Value} {key}\n"));
                    _file.Flush(flushToDisk: true);
                }
                catch
                {
                    _file.SetLength(end); // for example a full disk: do not leave half a line
                    throw;
                }
            }

            _owners.Add(id, key);
        }
    }

    public void Dispose() => _file?.Dispose();

    private void Load(FileStream file)
    {
        var text = new StreamReader(file, Encoding.ASCII).ReadToEnd();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split(' ');
            if (parts.Length != 2
                || !DeviceId.TryParse(parts[0], out var id)
                || !Convert.TryFromBase64String(parts[1], new byte[parts[1].Length], out var size)
                || size != 91
                || !_owners.TryAdd(id, parts[1]))
                SkippedLines++;
        }

        // Keep a line that a crash cut off separate from the next one.
        if (text.Length > 0 && text[^1] != '\n')
            file.Write("\n"u8);
    }
}
