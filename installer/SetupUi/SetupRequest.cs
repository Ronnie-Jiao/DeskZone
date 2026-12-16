using System;
using System.Collections.Generic;

namespace DeskZone.InstallerUi;

internal sealed class SetupRequest
{
    public bool Uninstall { get; private init; }

    public bool Silent { get; private init; }

    public bool CleanupSource { get; private init; }

    public string? SourceDirectory { get; private init; }

    public string? SandboxRoot { get; private init; }

    public string? LogPath { get; private init; }

    public string? InstallDirectory { get; private init; }

    public static SetupRequest Parse(IReadOnlyList<string> args)
    {
        var request = new SetupRequestBuilder();
        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            switch (argument.ToLowerInvariant())
            {
                case "--uninstall":
                    request.Uninstall = true;
                    break;
                case "--install":
                    request.Uninstall = false;
                    break;
                case "--silent":
                    request.Silent = true;
                    break;
                case "--cleanup-source":
                    request.CleanupSource = true;
                    break;
                case "--source":
                case "--sandbox":
                case "--log":
                case "--directory":
                    if (index + 1 >= args.Count)
                    {
                        throw new InvalidOperationException($"参数 {argument} 缺少取值。");
                    }

                    request.SetValue(argument, args[++index]);
                    break;
                default:
                    if (argument.StartsWith("--source=", StringComparison.OrdinalIgnoreCase))
                    {
                        request.SourceDirectory = argument["--source=".Length..];
                    }
                    else if (argument.StartsWith("--sandbox=", StringComparison.OrdinalIgnoreCase))
                    {
                        request.SandboxRoot = argument["--sandbox=".Length..];
                    }
                    else if (argument.StartsWith("--log=", StringComparison.OrdinalIgnoreCase))
                    {
                        request.LogPath = argument["--log=".Length..];
                    }
                    else if (argument.StartsWith("--directory=", StringComparison.OrdinalIgnoreCase))
                    {
                        request.InstallDirectory = argument["--directory=".Length..];
                    }

                    break;
            }
        }

        return request.Build();
    }

    private sealed class SetupRequestBuilder
    {
        public bool Uninstall { get; set; }

        public bool Silent { get; set; }

        public bool CleanupSource { get; set; }

        public string? SourceDirectory { get; set; }

        public string? SandboxRoot { get; set; }

        public string? LogPath { get; set; }

        public string? InstallDirectory { get; set; }

        public void SetValue(string name, string value)
        {
            switch (name.ToLowerInvariant())
            {
                case "--source":
                    SourceDirectory = value;
                    break;
                case "--sandbox":
                    SandboxRoot = value;
                    break;
                case "--log":
                    LogPath = value;
                    break;
                case "--directory":
                    InstallDirectory = value;
                    break;
            }
        }

        public SetupRequest Build() => new()
        {
            Uninstall = Uninstall,
            Silent = Silent,
            CleanupSource = CleanupSource,
            SourceDirectory = SourceDirectory,
            SandboxRoot = SandboxRoot,
            LogPath = LogPath,
            InstallDirectory = InstallDirectory
        };
    }
}
