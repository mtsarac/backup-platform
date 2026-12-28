namespace BackupPlatform.Agent.Platform.Windows.Tests;

public sealed class WindowsInstallerRightsTests
{
    private static string ScriptDirectory
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "deploy", "windows", "install.ps1");
                if (File.Exists(candidate)) return Path.GetDirectoryName(candidate)!;
            }
            throw new FileNotFoundException("deploy/windows/install.ps1 was not found above " + AppContext.BaseDirectory);
        }
    }

    [WindowsAdminFact]
    public void The_installer_grants_SeBackupPrivilege_and_the_uninstaller_revokes_it_without_adding_Backup_Operators()
    {
        var install = Path.Combine(ScriptDirectory, "install.ps1").Replace("'", "''");
        var uninstall = Path.Combine(ScriptDirectory, "Uninstall-BackupAgentService.ps1").Replace("'", "''");
        var account = "bp1247r" + Guid.NewGuid().ToString("N")[..8];
        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $errors = $null
            foreach ($file in @('{{install}}', '{{uninstall}}')) {
                $ast = [Management.Automation.Language.Parser]::ParseFile($file, [ref] $null, [ref] $errors)
                if ($errors) { throw ($errors | Out-String) }
                foreach ($function in $ast.FindAll({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] }, $false)) { Invoke-Expression $function.Extent.Text }
            }
            Add-Type -TypeDefinition @'
            using System;
            using System.Runtime.InteropServices;
            public static class BpRightQuery {
                [StructLayout(LayoutKind.Sequential)] struct U { public ushort Length, MaximumLength; public IntPtr Buffer; }
                [StructLayout(LayoutKind.Sequential)] struct O { public uint Length; public IntPtr RootDirectory, ObjectName; public uint Attributes; public IntPtr SecurityDescriptor, SecurityQualityOfService; }
                [DllImport("advapi32.dll")] static extern uint LsaOpenPolicy(ref U s, ref O a, uint access, out IntPtr p);
                [DllImport("advapi32.dll")] static extern uint LsaEnumerateAccountRights(IntPtr p, IntPtr sid, out IntPtr rights, out uint count);
                [DllImport("advapi32.dll")] static extern uint LsaFreeMemory(IntPtr buffer);
                [DllImport("advapi32.dll")] static extern uint LsaClose(IntPtr p);
                [DllImport("advapi32.dll")] static extern bool ConvertStringSidToSid(string s, out IntPtr sid);
                [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);
                public static bool Has(string sidString, string right) {
                    IntPtr sid;
                    if (!ConvertStringSidToSid(sidString, out sid)) return false;
                    IntPtr policy; IntPtr rights; uint count;
                    try {
                        U s = new U(); O a = new O(); a.Length = (uint)Marshal.SizeOf(typeof(O));
                        if (LsaOpenPolicy(ref s, ref a, 0x0811, out policy) != 0) return false;
                        try {
                            if (LsaEnumerateAccountRights(policy, sid, out rights, out count) != 0) return false;
                            try {
                                int size = Marshal.SizeOf(typeof(U));
                                for (uint i = 0; i < count; i++) {
                                    U item = (U)Marshal.PtrToStructure(IntPtr.Add(rights, (int)(i * size)), typeof(U));
                                    string name = Marshal.PtrToStringUni(item.Buffer, item.Length / 2);
                                    if (string.Equals(name, right, StringComparison.OrdinalIgnoreCase)) return true;
                                }
                                return false;
                            } finally { LsaFreeMemory(rights); }
                        } finally { LsaClose(policy); }
                    } finally { LocalFree(sid); }
                }
            }
            '@
            $password = 'Bp!1247-' + [Guid]::NewGuid().ToString('N') + '9a'
            $created = & net.exe user '{{account}}' $password /add /y /passwordchg:no /expires:never 2>&1
            if ($LASTEXITCODE -ne 0) { throw ($created | Out-String) }
            try {
                $sid = (New-Object Security.Principal.NTAccount '{{account}}').Translate([Security.Principal.SecurityIdentifier]).Value
                $before = [BpRightQuery]::Has($sid, 'SeBackupPrivilege')
                Grant-BackupAgentRight $sid 'SeBackupPrivilege'
                $granted = [BpRightQuery]::Has($sid, 'SeBackupPrivilege')
                $inGroup = @(Get-LocalGroupMember -Group 'Backup Operators' -ErrorAction SilentlyContinue | Where-Object { $_.SID -eq $sid }).Count
                Revoke-BackupAgentRight $sid 'SeBackupPrivilege'
                $revoked = [BpRightQuery]::Has($sid, 'SeBackupPrivilege')
                '{0}|{1}|{2}|{3}' -f $before, $granted, $inGroup, $revoked
            } finally {
                & net.exe user '{{account}}' /delete | Out-Null
            }
            """;
        var result = Processes.Run("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script]);
        Assert.True(result.ExitCode == 0, result.Output);
        Assert.Equal("False|True|0|False", result.Output);
    }
}
