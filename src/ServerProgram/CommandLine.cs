namespace DeskFerry.Server;

public static class CommandLine
{
    public const string Help = """
        Usage: DeskFerry.Server [--port NUMBER] [--data FOLDER]

          --port NUMBER   TCP port to listen on (default 7443)
          --data FOLDER   where the certificate and the device list are kept (default: data)
        """;

    /// <summary>Returns a description of the mistake, or null if all is well.</summary>
    public static string? Read(string[] args, out ServerOptions options)
    {
        options = new ServerOptions();
        for (var i = 0; i < args.Length; i += 2)
        {
            var name = args[i];
            if (name is not ("--port" or "--data"))
                return $"Unknown argument: {name}";
            if (i + 1 == args.Length)
                return $"{name} needs a value.";

            var value = args[i + 1];
            if (name == "--data")
                options = options with { DataFolder = value };
            else if (int.TryParse(value, out var port) && port is > 0 and <= 65535)
                options = options with { Port = port };
            else
                return $"Not a port number: {value}";
        }

        return null;
    }
}
