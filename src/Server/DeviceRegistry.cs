using System.Security.Cryptography;
using System.Text;
using DeskFerry.Core;

namespace DeskFerry.Server;

/// <summary>
/// Remembers which ID belongs to which device key. A text file with one line per device:
/// <c>ID base64-public-key</c>. Lines are only ever added.
/// </summary>
public sealed class DeviceRegistry : IDisposable
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DeviceId> _byKey = [];
    private readonly HashSet<DeviceId> _used = [];
    private readonly FileStream _file;

    private DeviceRegistry(FileStream file) => _file = file;

    public int Count { get { lock (_lock) return _byKey.Count; } }

    /// <summary>Damaged lines found while opening. They stay in the file but are not used.</summary>
    public int SkippedLines { get; private set; }

    /// <exception cref="IOException">The file is in use by another server, or cannot be opened.</exception>
    public static DeviceRegistry Open(string path)
    {
        var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 0);
        try
        {
            var registry = new DeviceRegistry(file);
            registry.Load();
            return registry;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public DeviceId? Find(byte[] publicKey)
    {
        lock (_lock)
            return _byKey.TryGetValue(Convert.ToBase64String(publicKey), out var id) ? id : null;
    }

    /// <summary>Returns the device's ID, making a new one if needed. A new ID is on disk before this returns.</summary>
    public DeviceId Register(byte[] publicKey)
    {
        lock (_lock)
        {
            var key = Convert.ToBase64String(publicKey);
            if (_byKey.TryGetValue(key, out var id))
                return id;

            do
                id = new DeviceId((uint)RandomNumberGenerator.GetInt32((int)DeviceId.Min, (int)DeviceId.Max + 1));
            while (_used.Contains(id));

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

            _byKey.Add(key, id);
            _used.Add(id);
            return id;
        }
    }

    public void Dispose() => _file.Dispose();

    private void Load()
    {
        var text = new StreamReader(_file, Encoding.ASCII).ReadToEnd();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split(' ');
            if (parts.Length != 2
                || !DeviceId.TryParse(parts[0], out var id)
                || !Convert.TryFromBase64String(parts[1], new byte[parts[1].Length], out var size)
                || size != 91
                || _used.Contains(id)
                || !_byKey.TryAdd(parts[1], id))
            {
                SkippedLines++;
                continue;
            }

            _used.Add(id);
        }

        // Keep a line that a crash cut off separate from the next one.
        if (text.Length > 0 && text[^1] != '\n')
            _file.Write("\n"u8);
    }
}
