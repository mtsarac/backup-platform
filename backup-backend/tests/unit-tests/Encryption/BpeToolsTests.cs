using System.Security.Cryptography;
using BackupPlatform.Encryption;
using BackupPlatform.Tools;

namespace BackupPlatform.UnitTests.Encryption;

public sealed class BpeToolsTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("bp-tools-").FullName;

    public void Dispose() => Directory.Delete(directory, recursive: true);

    private string Path(string name) => System.IO.Path.Combine(directory, name);

    private static async Task<(int Code, string Out, string Err)> RunAsync(Func<string[], TextWriter, TextWriter, Task<int>> tool, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await tool(args, output, error);
        return (code, output.ToString(), error.ToString());
    }

    private static async Task<(int Code, string Out, string Err)> Decrypt(string? code, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var status = await BpDecryptCli.RunAsync(args, output, error, new StringReader(code ?? string.Empty));
        return (status, output.ToString(), error.ToString());
    }

    private async Task<(string RecoveryPath, string Code, string ArtifactPath, byte[] Plaintext, string TenantKeyPath)> ArtifactAsync(string name)
    {
        using var recovery = RSA.Create(4096);
        var code = RecoveryFile.GenerateCode();
        var recoveryPath = Path($"{name}-recovery.pem");
        await File.WriteAllTextAsync(recoveryPath, RecoveryFile.Encrypt(recovery, code));
        using var tenant = RSA.Create(4096);
        var tenantKeyPath = Path($"{name}-tenant.pem");
        await File.WriteAllTextAsync(tenantKeyPath, tenant.ExportPkcs8PrivateKeyPem());
        var plaintext = RandomNumberGenerator.GetBytes(3 * (1 << 20) + 17);
        var artifactPath = Path($"{name}.bpe");
        await using (var artifact = File.Create(artifactPath))
        {
            await BpeEncryptor.EncryptAsync(new MemoryStream(plaintext), artifact, plaintext.Length,
                [new(BpeRecipientType.TenantWrap, 1, tenant), new(BpeRecipientType.PlatformRecovery, 1, recovery)]);
        }

        return (recoveryPath, code, artifactPath, plaintext, tenantKeyPath);
    }

    [Fact]
    public async Task RecoveryFileCodeIsReadFromStandardInputAndNormalizedDecryptsARealArtifact()
    {
        var (recoveryPath, code, artifact, plaintext, _) = await ArtifactAsync("rk");
        var outPath = Path("plain.bin");
        var typed = " " + code.ToLowerInvariant().Replace("-", " . ") + "\n";

        var result = await Decrypt(typed, "--in", artifact, "--out", outPath, "--recovery-file", recoveryPath);

        Assert.Equal(0, result.Code);
        Assert.Contains("platform-recovery", result.Out);
        Assert.Equal(plaintext, await File.ReadAllBytesAsync(outPath));
        Assert.False(File.Exists(outPath + ".partial"));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(outPath));
        }
    }

    [Fact]
    public async Task TheCodeIsNeverAcceptedAsACommandLineArgument()
    {
        var (recoveryPath, code, artifact, _, _) = await ArtifactAsync("rk");

        var result = await Decrypt(null, "--in", artifact, "--out", Path("plain.bin"), "--recovery-file", recoveryPath, "--code", code);
        var positional = await Decrypt(null, "--in", artifact, "--out", Path("plain.bin"), "--recovery-file", recoveryPath, code);

        Assert.Equal(2, result.Code);
        Assert.Contains("usage: bp-decrypt", result.Err);
        Assert.DoesNotContain(code, result.Err);
        Assert.DoesNotContain("--code", result.Err.Split("usage:")[1]);
        Assert.Equal(2, positional.Code);
        Assert.DoesNotContain(code, positional.Err);
        Assert.False(File.Exists(Path("plain.bin")));
    }

    [Fact]
    public async Task UnknownArgumentValuesAreNotRepeatedInErrors()
    {
        var secret = "unknown-secret-value";

        var result = await Decrypt(null, "--in", "a", "--out", "b", "--key", "c", secret);

        Assert.Equal(2, result.Code);
        Assert.DoesNotContain(secret, result.Err);
    }

    [Fact]
    public void InteractiveCodePromptReadsKeysWithoutEchoAndSupportsBackspace()
    {
        var keys = new Queue<ConsoleKeyInfo>([
            new('A', ConsoleKey.A, false, false, false),
            new('B', ConsoleKey.B, false, false, false),
            new('\b', ConsoleKey.Backspace, false, false, false),
            new('C', ConsoleKey.C, false, false, false),
            new('\r', ConsoleKey.Enter, false, false, false),
        ]);
        var intercepted = new List<bool>();

        var line = BpDecryptCli.ReadHiddenLine(intercept =>
        {
            intercepted.Add(intercept);
            return keys.Dequeue();
        });

        Assert.Equal("AC", line);
        Assert.All(intercepted, Assert.True);
    }

    [Fact]
    public void InteractiveCodePromptTreatsCtrlDAsEndOfInput()
    {
        var keys = new Queue<ConsoleKeyInfo>([
            new('A', ConsoleKey.A, false, false, false),
            new('\u0004', ConsoleKey.D, false, false, true),
        ]);

        var line = BpDecryptCli.ReadHiddenLine(_ => keys.Dequeue());

        Assert.Equal("A", line);
    }

    [Fact]
    public async Task MissingOrWrongCodeFailsPlainlyAndWritesNoPlaintext()
    {
        var (recoveryPath, code, artifact, _, _) = await ArtifactAsync("rk");
        var outPath = Path("plain.bin");

        var missing = await Decrypt(string.Empty, "--in", artifact, "--out", outPath, "--recovery-file", recoveryPath);
        var wrongCode = RecoveryFile.GenerateCode();
        var wrong = await Decrypt(wrongCode + "\n", "--in", artifact, "--out", outPath, "--recovery-file", recoveryPath);

        Assert.Equal(1, missing.Code);
        Assert.Contains("recovery code is required", missing.Err);
        Assert.Equal(1, wrong.Code);
        Assert.Contains("wrong", wrong.Err);
        Assert.DoesNotContain(code, wrong.Err);
        Assert.DoesNotContain(wrongCode, wrong.Err);
        Assert.False(File.Exists(outPath));
        Assert.False(File.Exists(outPath + ".partial"));
    }

    [Fact]
    public async Task TheTenantWrapKeyAlsoDecryptsAndTheToolNamesTheRecipientUsed()
    {
        var (_, _, artifact, plaintext, tenantKey) = await ArtifactAsync("rk");

        var result = await Decrypt(null, "--in", artifact, "--out", Path("plain.bin"), "--key", tenantKey);

        Assert.Equal(0, result.Code);
        Assert.Contains("tenant-wrap", result.Out);
        Assert.Equal(plaintext, await File.ReadAllBytesAsync(Path("plain.bin")));
    }

    [Fact]
    public async Task AKeyThatIsNotARecipientIsRefusedWithTheRecipientList()
    {
        var (_, _, artifact, _, _) = await ArtifactAsync("rk");
        using var stranger = RSA.Create(4096);
        var strangerPath = Path("stranger.pem");
        await File.WriteAllTextAsync(strangerPath, stranger.ExportPkcs8PrivateKeyPem());

        var result = await Decrypt(null, "--in", artifact, "--out", Path("plain.bin"), "--key", strangerPath);

        Assert.Equal(1, result.Code);
        Assert.Contains("not a recipient", result.Err);
        Assert.Contains("tenant-wrap", result.Err);
        Assert.Contains("platform-recovery", result.Err);
        Assert.False(File.Exists(Path("plain.bin")));
    }

    [Fact]
    public async Task ACorruptedArtifactNeverLeavesPlaintextBehind()
    {
        var (recoveryPath, code, artifact, _, _) = await ArtifactAsync("rk");
        var bytes = await File.ReadAllBytesAsync(artifact);
        bytes[^100] ^= 1;
        await File.WriteAllBytesAsync(artifact, bytes);

        var result = await Decrypt(code, "--in", artifact, "--out", Path("plain.bin"), "--recovery-file", recoveryPath);

        Assert.Equal(1, result.Code);
        Assert.False(File.Exists(Path("plain.bin")));
        Assert.False(File.Exists(Path("plain.bin.partial")));
        Assert.Empty(Directory.GetFiles(directory, "*.partial"));
    }

    [Fact]
    public async Task DecryptionNeverTouchesAnExistingPartialFile()
    {
        var (_, _, artifact, plaintext, tenantKey) = await ArtifactAsync("rk");
        var outPath = Path("plain.bin");
        await File.WriteAllTextAsync(outPath + ".partial", "do not touch");

        var result = await Decrypt(null, "--in", artifact, "--out", outPath, "--key", tenantKey);

        Assert.Equal(0, result.Code);
        Assert.Equal(plaintext, await File.ReadAllBytesAsync(outPath));
        Assert.Equal("do not touch", await File.ReadAllTextAsync(outPath + ".partial"));
    }

    [Theory]
    [InlineData("--in", "a", "--out", "b")]
    [InlineData("--in", "a", "--out", "b", "--key", "k", "--recovery-file", "r")]
    [InlineData("--in", "a", "--key", "k")]
    [InlineData("--bogus")]
    [InlineData("--in", "a", "--out", "b", "--key", "k", "--code", "c")]
    public async Task DecryptRejectsIncompleteOrAmbiguousUsage(params string[] args)
    {
        var result = await Decrypt(null, args);

        Assert.Equal(2, result.Code);
        Assert.Contains("usage: bp-decrypt", result.Err);
    }
}
