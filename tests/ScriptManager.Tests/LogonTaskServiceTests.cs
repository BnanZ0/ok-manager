using System.Security.Principal;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class LogonTaskServiceTests
{
    private const string UserSid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private static readonly SecurityIdentifier User = new(UserSid);
    private const string Logon = "<LogonTrigger><Enabled>true</Enabled></LogonTrigger>";

    private static string Xml(string userId, string triggers) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers>{triggers}</Triggers>
          <Principals><Principal id="Author"><UserId>{userId}</UserId></Principal></Principals>
        </Task>
        """;

    [Theory]
    [InlineData(@"\Clash Verge (Admin)", UserSid, Logon, true)]
    [InlineData(@"\Vendor\App", UserSid, "<LogonTrigger />", true)]
    [InlineData(@"\Vendor\App", UserSid, "<SessionStateChangeTrigger />", true)]
    [InlineData(@"\Vendor\App", "S-1-5-18", Logon, false)]
    [InlineData(@"\Vendor\App", "S-1-5-21-1111111111-2222222222-3333333333-1005", Logon, false)]
    [InlineData(@"\Vendor\App", UserSid, "<LogonTrigger><Enabled>false</Enabled></LogonTrigger>", false)]
    [InlineData(@"\Vendor\App", UserSid, "<CalendarTrigger />", false)]
    [InlineData(@"\Microsoft\Windows\App", UserSid, Logon, false)]
    [InlineData(@"\OK-Manager-AutoStart", UserSid, Logon, false)]
    public void IsEligible_OnlyOffersTheUsersThirdPartyLogonTasks(string path, string userId, string triggers, bool expected)
    {
        Assert.Equal(expected, LogonTaskService.IsEligible(path, Xml(userId, triggers), User));
    }

    [Fact]
    public void IsEligible_RejectsGroupTasks()
    {
        var xml = Xml(UserSid, Logon).Replace($"<UserId>{UserSid}</UserId>", "<GroupId>S-1-5-32-545</GroupId>");
        Assert.False(LogonTaskService.IsEligible(@"\Vendor\App", xml, User));
    }

    [Fact]
    public void MissingTask_IsReportedAsNull()
    {
        Assert.Null(new LogonTaskService().IsEnabled($@"\OKManagerTests\{Guid.NewGuid():N}"));
    }
}
