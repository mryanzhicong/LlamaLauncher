using System.Globalization;
using System.Text;
using LlamaLauncher.Models;

namespace LlamaLauncher.Services;

public sealed class CommandBuilder
{
    public List<string> BuildArguments(ServerPreset preset)
    {
        var args = new List<string>();

        var modelPath = PathHelper.ResolvePath(preset.ModelPath);
        if (!string.IsNullOrWhiteSpace(modelPath))
        {
            args.Add("-m");
            args.Add(modelPath);
        }

        if (preset.EnableVision && !string.IsNullOrWhiteSpace(preset.MmprojPath))
        {
            args.Add("--mmproj");
            args.Add(PathHelper.ResolvePath(preset.MmprojPath));
        }
        else
        {
            args.Add("--no-mmproj");
        }

        var host = string.IsNullOrWhiteSpace(preset.Host) ? "0.0.0.0" : preset.Host.Trim();
        args.Add("--host");
        args.Add(host);

        args.Add("--port");
        args.Add(preset.Port.ToString(CultureInfo.InvariantCulture));

        if (!string.IsNullOrWhiteSpace(preset.ApiKey))
        {
            args.Add("--api-key");
            args.Add(preset.ApiKey.Trim());
        }

        if (preset.GpuLayers <= 0)
        {
            args.Add("--device");
            args.Add("none");
        }

        args.Add("-ngl");
        args.Add(preset.GpuLayers.ToString(CultureInfo.InvariantCulture));

        args.Add("-c");
        args.Add(preset.ContextSize.ToString(CultureInfo.InvariantCulture));

        args.Add("-t");
        args.Add(preset.Threads.ToString(CultureInfo.InvariantCulture));

        args.Add("-tb");
        args.Add(preset.BatchThreads.ToString(CultureInfo.InvariantCulture));

        args.Add("-np");
        args.Add(preset.ParallelSlots.ToString(CultureInfo.InvariantCulture));

        if (!string.IsNullOrWhiteSpace(preset.Reasoning))
        {
            args.Add("--reasoning");
            args.Add(preset.Reasoning.Trim());
        }

        if (preset.UseJinja)
        {
            args.Add("--jinja");
        }

        args.Add("--temp");
        args.Add(preset.Temperature.ToString("0.###", CultureInfo.InvariantCulture));

        args.Add("--top-p");
        args.Add(preset.TopP.ToString("0.###", CultureInfo.InvariantCulture));

        args.Add("--top-k");
        args.Add(preset.TopK.ToString(CultureInfo.InvariantCulture));

        if (!string.IsNullOrWhiteSpace(preset.ExtraArgs))
        {
            args.AddRange(SplitCommandLineArgs(preset.ExtraArgs));
        }

        return args;
    }

    public string BuildPreview(string llamaServerPath, ServerPreset preset)
    {
        var exe = PathHelper.ResolvePath(llamaServerPath);
        if (string.IsNullOrWhiteSpace(exe))
            exe = "llama-server.exe";

        var args = BuildArguments(preset);
        var sb = new StringBuilder();
        sb.Append(QuoteIfNeeded(exe));
        foreach (var arg in args)
        {
            sb.Append(' ');
            sb.Append(QuoteIfNeeded(arg));
        }
        return sb.ToString();
    }

    public static List<string> SplitCommandLineArgs(string input)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(input))
            return result;

        var current = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < input.Length && input[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
            result.Add(current.ToString());

        return result;
    }

    private static string QuoteIfNeeded(string arg)
    {
        if (string.IsNullOrEmpty(arg))
            return "\"\"";

        if (arg.Any(ch => char.IsWhiteSpace(ch) || ch == '"'))
        {
            return $"\"{arg.Replace("\"", "\\\"")}\"";
        }

        return arg;
    }
}
