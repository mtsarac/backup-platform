namespace BackupPlatform.Tools;

internal sealed class CliArguments
{
    private readonly Dictionary<string, List<string>> values = [];

    public static CliArguments? Parse(IReadOnlyList<string> args, IReadOnlySet<string> options, out string? error)
    {
        var parsed = new CliArguments();
        error = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (!options.Contains(args[i]))
            {
                error = "unexpected argument";
                return null;
            }
            if (i + 1 >= args.Count)
            {
                error = $"incomplete argument '{args[i]}'";
                return null;
            }

            if (!parsed.values.TryGetValue(args[i], out var list))
            {
                parsed.values[args[i]] = list = [];
            }

            list.Add(args[++i]);
        }

        return parsed;
    }

    public IReadOnlyList<string> All(string option) => values.TryGetValue(option, out var list) ? list : [];

    public string? Single(string option) => All(option) is [var only] ? only : null;

    public bool Has(string option) => values.ContainsKey(option);
}
