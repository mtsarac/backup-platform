using BackupPlatform.Agent.Host;

namespace BackupPlatform.AgentTests;

public sealed class AgentInstanceTests
{
    [Theory]
    [InlineData(null, "BackupAgent", "BackupAgentUpdate")]
    [InlineData("", "BackupAgent", "BackupAgentUpdate")]
    [InlineData("tenant-b", "BackupAgent-tenant-b", "BackupAgentUpdate-tenant-b")]
    public void A_named_instance_gets_its_own_Windows_service_and_update_task_and_the_default_keeps_the_existing_names(string? instance, string service, string task)
    {
        Assert.Equal(service, AgentInstance.WindowsServiceName(instance));
        Assert.Equal(task, AgentInstance.WindowsUpdateTaskName(instance));
    }

    [Theory]
    [InlineData(null, "NT SERVICE\\BackupAgent")]
    [InlineData("i383", "NT SERVICE\\BackupAgent-i383")]
    public void The_enrollment_bootstrap_expects_the_virtual_account_of_its_own_service(string? instance, string account) =>
        Assert.Equal(account, AgentInstance.WindowsServiceAccount(instance));

    [Theory]
    [InlineData("Tenant")]
    [InlineData("-b")]
    [InlineData("a b")]
    [InlineData("..")]
    [InlineData("a\\b")]
    [InlineData("abcdefghijklmnopq")]
    public void An_unsafe_instance_name_is_refused(string instance) =>
        Assert.Throws<InvalidDataException>(() => AgentInstance.WindowsServiceName(instance));

    [Theory]
    [InlineData(null, null)]
    [InlineData("\"tenant-b\"", "tenant-b")]
    public void Update_settings_carry_the_instance_of_the_installation(string? json, string? expected)
    {
        var path = WriteSettings(json);
        try { Assert.Equal(expected, AgentUpdateCommands.ReadSettings(path).Instance); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Update_settings_with_an_unsafe_instance_are_refused()
    {
        var path = WriteSettings("\"..\\\\BackupAgent\"");
        try { Assert.Throws<InvalidDataException>(() => AgentUpdateCommands.ReadSettings(path)); }
        finally { File.Delete(path); }
    }

    private static string WriteSettings(string? instance)
    {
        var root = Path.GetTempPath();
        var path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".json");
        var directory = System.Text.Json.JsonSerializer.Serialize(root);
        var extra = instance is null ? "" : $",\"Instance\":{instance}";
        File.WriteAllText(path, $"{{\"Root\":{directory},\"Staging\":{directory},\"Store\":{directory},\"TrustedKeys\":{{\"k\":\"v\"}}{extra}}}");
        return path;
    }
}
