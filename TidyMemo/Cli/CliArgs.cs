using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TidyMemo.Cli;

public sealed class CliParsedArgs
{
    public List<string> Positionals { get; } = new();
    public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> Options { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool HasFlag(params string[] names) => names.Any(n => Flags.Contains(n));

    public string? GetOption(params string[] names)
    {
        foreach (var name in names)
        {
            if (Options.TryGetValue(name, out var values) && values.Count > 0)
                return values[^1];
        }
        return null;
    }

    public IReadOnlyList<string> GetOptions(params string[] names)
    {
        var result = new List<string>();
        foreach (var name in names)
        {
            if (Options.TryGetValue(name, out var values))
                result.AddRange(values);
        }
        return result;
    }

    public bool TryGetInt(string name, out int value, int defaultValue = 0)
    {
        value = defaultValue;
        var raw = GetOption(name);
        if (raw is null) return true;
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    public bool TryGetDouble(string name, out double value, double defaultValue = 0)
    {
        value = defaultValue;
        var raw = GetOption(name);
        if (raw is null) return true;
        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    public bool TryGetBoolOption(string name, out bool? value)
    {
        value = null;
        var raw = GetOption(name);
        if (raw is null) return true;
        if (raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw is "1" or "yes" or "on")
        {
            value = true;
            return true;
        }
        if (raw.Equals("false", StringComparison.OrdinalIgnoreCase) || raw is "0" or "no" or "off")
        {
            value = false;
            return true;
        }
        return false;
    }

    public static bool TryParse(
        IReadOnlyList<string> args,
        IReadOnlySet<string> knownFlags,
        IReadOnlySet<string> knownValueOptions,
        out CliParsedArgs parsed,
        out string? error)
    {
        parsed = new CliParsedArgs();
        error = null;
        var stopOptions = false;

        for (var i = 0; i < args.Count; i++)
        {
            var token = args[i];
            if (!stopOptions && token == "--")
            {
                stopOptions = true;
                continue;
            }

            if (!stopOptions && token.StartsWith('-') && token.Length > 1)
            {
                // Support --opt=value
                var eqIndex = token.IndexOf('=');
                if (eqIndex > 1)
                {
                    var key = token[..eqIndex];
                    var val = token[(eqIndex + 1)..];
                    if (!knownValueOptions.Contains(key))
                    {
                        error = $"Unknown option: {key}";
                        return false;
                    }
                    AddOption(parsed, key, val);
                    continue;
                }

                if (knownFlags.Contains(token))
                {
                    parsed.Flags.Add(token);
                    continue;
                }

                if (knownValueOptions.Contains(token))
                {
                    if (++i >= args.Count)
                    {
                        error = $"Missing value after {token}.";
                        return false;
                    }
                    AddOption(parsed, token, args[i]);
                    continue;
                }

                // Allow negative numbers as positional arguments when not a known option
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                {
                    parsed.Positionals.Add(token);
                    continue;
                }

                error = $"Unknown option: {token}";
                return false;
            }

            parsed.Positionals.Add(token);
        }

        return true;
    }

    private static void AddOption(CliParsedArgs parsed, string key, string value)
    {
        if (!parsed.Options.TryGetValue(key, out var list))
        {
            list = new List<string>();
            parsed.Options[key] = list;
        }
        list.Add(value);
    }
}
