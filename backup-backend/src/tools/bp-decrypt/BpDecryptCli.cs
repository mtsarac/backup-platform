using System.Security.Cryptography;
using BackupPlatform.Encryption;

namespace BackupPlatform.Tools;

internal static class BpDecryptCli
{
    private const string Usage =
        "usage: bp-decrypt --in <artifact.bpe> --out <plaintext> (--key <private-key.pem> | --recovery-file <recovery-file.pem>)";

    private static readonly HashSet<string> Options = ["--in", "--out", "--key", "--recovery-file"];

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, TextReader? input = null)
    {
        var parsed = CliArguments.Parse(args, Options, out var parseError);
        var inPath = parsed?.Single("--in");
        var outPath = parsed?.Single("--out");
        var keyPath = parsed?.Single("--key");
        var recoveryPath = parsed?.Single("--recovery-file");
        var exactlyOneKeySource = parsed is not null && (parsed.Has("--key") ? keyPath is not null && !parsed.Has("--recovery-file") : recoveryPath is not null);
        if (parsed is null || inPath is null || outPath is null || !exactlyOneKeySource)
        {
            await error.WriteLineAsync(parseError is null ? Usage : $"bp-decrypt: {parseError}\n{Usage}");
            return 2;
        }

        var temp = outPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            using var rsa = keyPath is not null
                ? ImportKey(await File.ReadAllTextAsync(keyPath))
                : RecoveryFile.Import(await File.ReadAllTextAsync(recoveryPath!), await ReadRecoveryCodeAsync(input, error));
            var keyId = BpeKeyId.FromSpki(rsa.ExportSubjectPublicKeyInfo());
            IReadOnlyList<BpeRecipientEntry> recipients;
            await using (var header = File.OpenRead(inPath))
            {
                recipients = await BpeDecryptor.ReadRecipientsAsync(header);
            }

            var match = recipients.FirstOrDefault(recipient => recipient.KeyId == keyId);
            if (match is null)
            {
                await error.WriteLineAsync($"bp-decrypt: the supplied key (key_id {keyId}) is not a recipient of this artifact. Recipients: "
                    + string.Join(", ", recipients.Select(recipient => $"{recipient.Type.WireName()} v{recipient.KeyVersion} key_id {recipient.KeyId}")));
                return 1;
            }

            var fileOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            await using (var artifact = File.OpenRead(inPath))
            await using (var plaintext = new FileStream(temp, fileOptions))
            {
                await BpeDecryptor.DecryptAsync(artifact, plaintext, rsa);
            }

            File.Move(temp, outPath, overwrite: true);
            await output.WriteLineAsync($"decrypted with {match.Type.WireName()} recipient (key version {match.KeyVersion}, key_id {match.KeyId})");
            return 0;
        }
        catch (Exception exception) when (exception is BpeFormatException or RecoveryFileException or IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            File.Delete(temp);
            await error.WriteLineAsync($"bp-decrypt: {exception.Message}");
            return 1;
        }
    }

    private static async Task<string> ReadRecoveryCodeAsync(TextReader? input, TextWriter error)
    {
        if (input is not null) return (await input.ReadLineAsync() ?? string.Empty).Trim();
        if (Console.IsInputRedirected) return (await Console.In.ReadLineAsync() ?? string.Empty).Trim();
        await error.WriteAsync("Recovery code: ");
        var code = ReadHiddenLine();
        await error.WriteLineAsync();
        return code.Trim();
    }

    internal static string ReadHiddenLine(Func<bool, ConsoleKeyInfo>? readKey = null)
    {
        readKey ??= intercept => Console.ReadKey(intercept);
        var characters = new List<char>();
        while (true)
        {
            var key = readKey(true);
            if (key.Key == ConsoleKey.Enter || key.KeyChar == '\u0004' || (key.Key == ConsoleKey.D && key.Modifiers.HasFlag(ConsoleModifiers.Control))) return new string(characters.ToArray());
            if (key.Key == ConsoleKey.Backspace)
            {
                if (characters.Count > 0) characters.RemoveAt(characters.Count - 1);
                continue;
            }
            if (!char.IsControl(key.KeyChar)) characters.Add(key.KeyChar);
        }
    }

    private static RSA ImportKey(string pem)
    {
        var rsa = RSA.Create();
        rsa.ImportFromPem(pem);
        return rsa;
    }
}
