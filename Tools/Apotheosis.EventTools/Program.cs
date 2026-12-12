namespace Apotheosis.EventTools;

internal static class Program
{
    public static int Main(string[] args)
    {
        string? projectDir = null;
        string? registryArg = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--project-dir" when i + 1 < args.Length:
                    projectDir = args[++i];
                    break;
                case "--registry" when i + 1 < args.Length:
                    registryArg = args[++i];
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(projectDir) || string.IsNullOrWhiteSpace(registryArg))
        {
            Console.Error.WriteLine("error APOEV001: 缺少必需参数 --project-dir 或 --registry。");
            return 1;
        }

        string fullProjectDir = Path.GetFullPath(projectDir);
        if (!Directory.Exists(fullProjectDir))
        {
            Console.Error.WriteLine($"error APOEV001: 项目目录不存在：'{fullProjectDir}'。");
            return 1;
        }

        string registryPath = Path.IsPathRooted(registryArg)
            ? Path.GetFullPath(registryArg)
            : Path.GetFullPath(Path.Combine(fullProjectDir, registryArg));

        try
        {
            List<string> activeEvents = EventSourceScanner.ScanActiveEvents(fullProjectDir);
            if (!EventRegistryFile.TrySync(registryPath, activeEvents, out bool fileWritten, out string? errorMessage))
            {
                Console.Error.WriteLine(errorMessage);
                return 1;
            }

            if (fileWritten)
            {
                string relPath = Path.GetRelativePath(fullProjectDir, registryPath);
                Console.WriteLine($"[Apotheosis.EventTools] Synced {relPath} ({activeEvents.Count} active event(s))");
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error APOEV099: 同步事件注册表失败：{ex.Message}");
            return 1;
        }
    }
}
