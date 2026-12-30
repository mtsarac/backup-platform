using System.Security.Cryptography;
using System.Text;
using BackupPlatform.Encryption;

namespace BackupPlatform.UnitTests.Encryption;

public sealed class BpeRecoveryTests
{
    private static readonly RSA Master = RSA.Create(4096);
    private static readonly string MasterPrivatePem = Master.ExportPkcs8PrivateKeyPem();
    private static readonly RSA TenantA = RSA.Create(4096);
    private static readonly RSA TenantB = RSA.Create(4096);
    private static readonly RSA TenantRecovery = RSA.Create(4096);

    private static RSA RecoveryPublic()
    {
        var rsa = RSA.Create();
        rsa.ImportFromPem(Master.ExportSubjectPublicKeyInfoPem());
        return rsa;
    }

    private static async Task<byte[]> SealAsync(byte[] data, RSA tenantWrap, bool withTenantRecovery = false)
    {
        using var recovery = RecoveryPublic();
        var recipients = new List<BpeRecipient> { new(BpeRecipientType.TenantWrap, 1, tenantWrap), new(BpeRecipientType.PlatformRecovery, 1, recovery) };
        if (withTenantRecovery)
        {
            recipients.Add(new BpeRecipient(BpeRecipientType.TenantRecovery, 1, TenantRecovery));
        }

        using var output = new MemoryStream();
        await BpeEncryptor.EncryptAsync(new MemoryStream(data), output, data.Length, recipients, new BpeEncryptOptions(1024));
        return output.ToArray();
    }

    private static async Task<byte[]> OpenAsync(byte[] artifact, RSA key)
    {
        using var output = new MemoryStream();
        await BpeDecryptor.DecryptAsync(new MemoryStream(artifact), output, key);
        return output.ToArray();
    }

    [Fact]
    public async Task TenantWrapPrivateKeyMissingAndRecoveryKeyMissingCannotDecrypt()
    {
        var artifact = await SealAsync(RandomNumberGenerator.GetBytes(3000), TenantA);

        await Assert.ThrowsAsync<BpeFormatException>(() => OpenAsync(artifact, TenantB));
        var code = RecoveryFile.GenerateCode();
        var wrongFile = RecoveryFile.Encrypt(TenantRecovery, code);
        using var wrongRecovery = RecoveryFile.Import(wrongFile, code);
        await Assert.ThrowsAsync<BpeFormatException>(() => OpenAsync(artifact, wrongRecovery));
    }

    [Fact]
    public async Task TenantWrapPrivateKeyMissingButRecoveryKeyPresentDecrypts()
    {
        var data = RandomNumberGenerator.GetBytes(3000);
        var artifact = await SealAsync(data, TenantA);
        var code = RecoveryFile.GenerateCode();

        using var recovery = RecoveryFile.Import(RecoveryFile.Encrypt(Master, code), code);

        Assert.Equal(data, await OpenAsync(artifact, recovery));
    }

    [Fact]
    public async Task TenantARecipientKeyCannotOpenTenantBArtifact()
    {
        var artifact = await SealAsync(RandomNumberGenerator.GetBytes(100), TenantB);

        await Assert.ThrowsAsync<BpeFormatException>(() => OpenAsync(artifact, TenantA));
    }

    [Fact]
    public async Task TenantRecoveryRecipientIsSelectedByItsKeyId()
    {
        var data = RandomNumberGenerator.GetBytes(2048);
        var artifact = await SealAsync(data, TenantA, withTenantRecovery: true);

        Assert.Equal(data, await OpenAsync(artifact, TenantRecovery));
        Assert.Equal(
            [BpeRecipientType.TenantWrap, BpeRecipientType.PlatformRecovery, BpeRecipientType.TenantRecovery],
            (await BpeDecryptor.ReadRecipientsAsync(new MemoryStream(artifact))).Select(recipient => recipient.Type));
    }

    [Fact]
    public async Task ATamperedKeyIdMatchesNoRecipient()
    {
        var artifact = await SealAsync(RandomNumberGenerator.GetBytes(100), TenantA);
        var keyId = Encoding.ASCII.GetBytes(BpeFormat.KeyId(TenantA));
        var at = artifact.AsSpan().IndexOf(keyId);
        artifact[at + keyId.Length - 1] = (byte)(artifact[at + keyId.Length - 1] == '0' ? '1' : '0');

        var failure = await Assert.ThrowsAsync<BpeFormatException>(() => OpenAsync(artifact, TenantA));
        Assert.Contains("No recipient matches", failure.Message);
    }

    [Fact]
    public async Task LastChunkTagFlipIsRejected()
    {
        var artifact = await SealAsync(RandomNumberGenerator.GetBytes(2500), TenantA);
        artifact[^1] ^= 0x80;

        await Assert.ThrowsAsync<BpeFormatException>(() => OpenAsync(artifact, TenantA));
    }

    [Fact]
    public void GeneratedCodeHasAtLeast128BitsAndNoLookalikes()
    {
        var code = RecoveryFile.GenerateCode();
        var groups = code.Split('-');

        Assert.All(groups, group => Assert.Equal(4, group.Length));
        var characters = string.Concat(groups);
        Assert.DoesNotContain(characters, character => character is '0' or '1' or 'I' or 'O');
        Assert.All(characters, character => Assert.True(char.IsAsciiLetterUpper(character) || char.IsAsciiDigit(character)));
        Assert.True(characters.Length * Math.Log2(32) >= 128);
        Assert.NotEqual(code, RecoveryFile.GenerateCode());
    }

    [Fact]
    public void EncryptedRecoveryFileIsStandardPkcs8PemAndAcceptsAnyCodeFormat()
    {
        var code = RecoveryFile.GenerateCode();
        var file = RecoveryFile.Encrypt(Master, code);

        Assert.StartsWith("-----BEGIN ENCRYPTED PRIVATE KEY-----", file);
        Assert.DoesNotContain(MasterPrivatePem, file);
        Assert.DoesNotContain("BEGIN PRIVATE KEY", file);
        var typed = " " + string.Join("  ", code.ToLowerInvariant().Replace("-", " _ ").ToCharArray()) + "\n";
        using var imported = RecoveryFile.Import(file, typed);

        Assert.Equal(Master.ExportSubjectPublicKeyInfo(), imported.ExportSubjectPublicKeyInfo());
    }

    [Fact]
    public void WrongOrMissingCodeCannotOpenTheRecoveryFile()
    {
        var code = RecoveryFile.GenerateCode();
        var file = RecoveryFile.Encrypt(Master, code);

        var missing = Assert.Throws<RecoveryFileException>(() => RecoveryFile.Import(file, " "));
        var wrong = Assert.Throws<RecoveryFileException>(() => RecoveryFile.Import(file, RecoveryFile.GenerateCode()));

        Assert.Contains("recovery code is required", missing.Message);
        Assert.Contains("wrong", wrong.Message);
        Assert.DoesNotContain(code, wrong.Message);
    }
}
