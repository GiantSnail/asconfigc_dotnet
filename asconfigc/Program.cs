using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CSConfigC;

// --- 1. 数据模型 (Models) ---

public class AsConfig
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "app"; // 'app' (mxmlc) or 'lib' (compc)

    [JsonPropertyName("config")]
    public string Config { get; set; } = "royale";

    [JsonPropertyName("compilerOptions")]
    public Dictionary<string, object> CompilerOptions { get; set; } = new();

    [JsonPropertyName("files")]
    public string[] Files { get; set; }

    [JsonPropertyName("copySourcePathAssets")]
    public bool CopySourcePathAssets { get; set; } = false;

    [JsonPropertyName("htmlTemplate")]
    public string HtmlTemplate { get; set; }
}

// --- 2. 简单的控制台输出助手 (替代 Spectre.Console) ---

public static class Log
{
    public static void Info(string message)
    {
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.WriteLine(message);
        Console.ResetColor();
    }

    public static void Success(string message)
    {
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine(message);
        Console.ResetColor();
    }

    public static void Warning(string message)
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine(message);
        Console.ResetColor();
    }

    public static void Error(string message)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine(message);
        Console.ResetColor();
    }

    public static void Step(string message)
    {
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.WriteLine($"==> {message}");
        Console.ResetColor();
    }
}

// --- 3. 核心业务逻辑 ---

public static class CompilerService
{
    public static async Task ExecuteAsync(string projectPath, string sdkPath, bool clean, bool debug)
    {
        // 1. 解析路径
        string currentDir = Directory.GetCurrentDirectory();
        string configFile = Path.Combine(currentDir, projectPath ?? "asconfig.json");

        if (!File.Exists(configFile))
        {
            Log.Error($"Error: Config file not found at {configFile}");
            return;
        }

        Log.Info($"Loading config: {configFile}");

        // 2. 读取并反序列化
        var jsonOptions = new JsonSerializerOptions
        {
            ReadCommentHandling = JsonCommentHandling.Skip,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true
        };

        AsConfig config;
        try
        {
            string jsonString = File.ReadAllText(configFile);
            config = JsonSerializer.Deserialize<AsConfig>(jsonString, jsonOptions);
        }
        catch (Exception ex)
        {
            Log.Error($"Error parsing JSON: {ex.Message}");
            return;
        }

        // 3. 确定编译器模式
        bool isLib = config.Type == "lib";
        string compilerBin = isLib ? "compc" : "mxmlc";

        // 4. 构建参数列表
        List<string> args = BuildArguments(config, Path.GetDirectoryName(configFile), sdkPath, debug);

        // 5. 清理 Output (如果需要)
        string outputVal = GetOutputPath(config);
        if (clean && !string.IsNullOrEmpty(outputVal))
        {
            string fullOutPath = Path.Combine(Path.GetDirectoryName(configFile), outputVal);
            CleanOutput(fullOutPath);
        }

        // 6. 执行编译器
        Log.Step($"Compiling with {compilerBin}...");
        int exitCode = await RunProcessAsync(sdkPath, compilerBin, args);

        if (exitCode != 0)
        {
            Log.Error($"Compilation failed with exit code {exitCode}");
            return;
        }

        // 7. 后处理：资源拷贝与 HTML 模板
        if (!string.IsNullOrEmpty(outputVal))
        {
            string projectRoot = Path.GetDirectoryName(configFile);

            // 确定输出目录
            string outputDir;
            if (Path.HasExtension(outputVal))
                outputDir = Path.GetDirectoryName(Path.Combine(projectRoot, outputVal));
            else
                outputDir = Path.Combine(projectRoot, outputVal);

            // 确保输出目录存在
            if (!Directory.Exists(outputDir) && !string.IsNullOrEmpty(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            if (config.CopySourcePathAssets)
            {
                CopyAssets(config, projectRoot, outputDir);
            }

            if (!string.IsNullOrEmpty(config.HtmlTemplate) && !isLib)
            {
                ProcessHtmlTemplate(config, projectRoot, outputDir);
            }
        }

        Log.Success("Build Success!");
    }

    private static List<string> BuildArguments(AsConfig config, string projectRoot, string sdkPath, bool forceDebug)
    {
        var args = new List<string>();

        // 加载基础配置
        if (!string.IsNullOrEmpty(config.Config))
        {
            args.Add($"+configname={config.Config}");
        }

        // 遍历 CompilerOptions
        foreach (var kvp in config.CompilerOptions)
        {
            string key = kvp.Key;
            object value = kvp.Value;

            if (key == "debug" && forceDebug) value = true;

            // 处理数组 (使用 +=)
            if (value is JsonElement je && je.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in je.EnumerateArray())
                {
                    string resolvedPath = ResolvePath(projectRoot, item.ToString());
                    args.Add($"-{key}+={resolvedPath}");
                }
            }
            else if (value is JsonElement jeBool && (jeBool.ValueKind == JsonValueKind.True || jeBool.ValueKind == JsonValueKind.False))
            {
                args.Add($"-{key}={jeBool.GetBoolean().ToString().ToLower()}");
            }
            else
            {
                string valStr = value.ToString();
                if (key == "output") valStr = Path.Combine(projectRoot, valStr);
                args.Add($"-{key}={valStr}");
            }
        }

        // 添加主文件
        if (config.Files != null && config.Files.Length > 0)
        {
            string mainFile = Path.Combine(projectRoot, config.Files[config.Files.Length - 1]);
            args.Add(mainFile);
        }

        return args;
    }

    private static string ResolvePath(string root, string path)
    {
        if (Path.IsPathRooted(path)) return path;
        return Path.GetFullPath(Path.Combine(root, path));
    }

    private static string GetOutputPath(AsConfig config)
    {
        if (config.CompilerOptions.ContainsKey("output"))
        {
            return config.CompilerOptions["output"].ToString();
        }
        return null;
    }

    private static void CleanOutput(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Log.Info($"Cleaning output directory: {path}");
                Directory.Delete(path, true);
            }
            else if (File.Exists(path))
            {
                Log.Info($"Cleaning output file: {path}");
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"Failed to clean: {ex.Message}");
        }
    }

    private static async Task<int> RunProcessAsync(string sdkPath, string binName, List<string> args)
    {
        string executable = binName;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            executable += ".bat";
        }

        string fullPath = Path.Combine(sdkPath, "bin", executable);

        if (!File.Exists(fullPath))
        {
            Log.Error($"Compiler executable not found at: {fullPath}");
            return -1;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = fullPath,
            UseShellExecute = false,
            // 如果你想捕获输出并自己打印，设为 true；
            // 如果你想让编译器直接写到控制台(支持颜色)，设为 false
            RedirectStandardOutput = false,
            RedirectStandardError = false
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo);
        if (process == null) return -1;

        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    // --- 资源拷贝 ---
    public static void CopyAssets(AsConfig config, string projectRoot, string outputDir)
    {
        Log.Step("Copying assets...");

        if (!config.CompilerOptions.ContainsKey("source-path")) return;

        var sourcePaths = new List<string>();
        var je = (JsonElement)config.CompilerOptions["source-path"];

        if (je.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in je.EnumerateArray())
                sourcePaths.Add(ResolvePath(projectRoot, item.ToString()));
        }

        foreach (var srcPath in sourcePaths)
        {
            if (!Directory.Exists(srcPath)) continue;

            var files = Directory.GetFiles(srcPath, "*.*", SearchOption.AllDirectories);
            foreach (var file in files)
            {
                string ext = Path.GetExtension(file).ToLower();
                if (ext == ".as" || ext == ".mxml" || ext == ".properties") continue;

                string relPath = Path.GetRelativePath(srcPath, file);
                string destFile = Path.Combine(outputDir, relPath);

                Directory.CreateDirectory(Path.GetDirectoryName(destFile));
                File.Copy(file, destFile, true);
            }
        }
    }

    // --- HTML 模板 ---
    public static void ProcessHtmlTemplate(AsConfig config, string projectRoot, string outputDir)
    {
        string templatePath = ResolvePath(projectRoot, config.HtmlTemplate);
        if (!File.Exists(templatePath))
        {
            Log.Warning($"Warning: HTML template not found at {templatePath}");
            return;
        }

        Log.Step("Processing HTML template...");

        string content = File.ReadAllText(templatePath);

        string mainFile = "";
        if (config.Files != null && config.Files.Length > 0)
            mainFile = Path.GetFileNameWithoutExtension(config.Files[config.Files.Length - 1]);

        // 基础替换逻辑
        content = content.Replace("${application}", mainFile);
        content = content.Replace("${title}", mainFile);
        content = content.Replace("${bgcolor}", "#ffffff");
        content = content.Replace("${width}", "100%");
        content = content.Replace("${height}", "100%");
        content = content.Replace("${swf}", mainFile);

        string destHtml = Path.Combine(outputDir, "index.html");
        File.WriteAllText(destHtml, content);
    }
}

// --- 4. 程序入口 (原生解析) ---

class Program
{
    static async Task<int> Main(string[] args)
    {
        string projectPath = "asconfig.json";
        string sdkPath = null;
        bool clean = false;
        bool debug = false;

        // 简单的参数解析循环
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];

            if (arg == "--project" || arg == "-p")
            {
                if (i + 1 < args.Length) projectPath = args[++i];
            }
            else if (arg == "--sdk" || arg == "-s")
            {
                if (i + 1 < args.Length) sdkPath = args[++i];
            }
            else if (arg == "--clean" || arg == "-c")
            {
                clean = true;
            }
            else if (arg == "--debug" || arg == "-d")
            {
                debug = true;
            }
            else if (arg == "--help" || arg == "-h")
            {
                PrintHelp();
                return 0;
            }
        }

        // 自动发现 SDK
        if (string.IsNullOrEmpty(sdkPath))
        {
            sdkPath = Environment.GetEnvironmentVariable("ROYALE_HOME");
            if (string.IsNullOrEmpty(sdkPath))
                sdkPath = Environment.GetEnvironmentVariable("FLEX_HOME");
        }

        if (string.IsNullOrEmpty(sdkPath))
        {
            Log.Error("Error: SDK path not specified and neither ROYALE_HOME nor FLEX_HOME are set.");
            Log.Info("Usage: --sdk <path/to/sdk>");
            return 1;
        }

        try
        {
            await CompilerService.ExecuteAsync(projectPath, sdkPath, clean, debug);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error($"Unexpected error: {ex.Message}");
            Log.Error(ex.StackTrace);
            return 1;
        }
    }

    static void PrintHelp()
    {
        Console.WriteLine("CSConfigC - C# port of asconfigc");
        Console.WriteLine("Usage: CSConfigC [options]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --project, -p <path>   Path to asconfig.json file (default: asconfig.json)");
        Console.WriteLine("  --sdk, -s <path>       Path to Royale/Flex SDK");
        Console.WriteLine("  --clean, -c            Clean output directory before building");
        Console.WriteLine("  --debug, -d            Force debug mode");
        Console.WriteLine("  --help, -h             Show this help");
    }
}