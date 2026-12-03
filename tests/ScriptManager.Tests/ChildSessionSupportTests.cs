using System.Security.Principal;
using ScriptManager.Core.Models;
using ScriptManager.Win32;

namespace ScriptManager.Tests;

public sealed class ChildSessionSupportTests
{
    [Theory]
    [InlineData("S-1-5-21-1111111111-2222222222-3333333333-1001", true)]
    [InlineData("S-1-12-1-1111111111-2222222222-3333333333-4444444444", true)]
    [InlineData("S-1-5-18", false)] // SYSTEM
    [InlineData("S-1-5-19", false)] // LOCAL SERVICE
    [InlineData("S-1-5-20", false)] // NETWORK SERVICE
    [InlineData("S-1-5-90-0-15", false)] // DWM-15
    [InlineData("S-1-5-96-0-15", false)] // UMFD-15
    public void IsUserAccountSid_AcceptsOnlyRealUsers(string sid, bool expected)
    {
        Assert.Equal(expected, ChildSessionProcessLauncher.IsUserAccountSid(new SecurityIdentifier(sid)));
    }

    [Fact]
    public void IsUserAccountSid_RejectsUnknownAccount()
    {
        Assert.False(ChildSessionProcessLauncher.IsUserAccountSid(null));
    }

    [Fact]
    public void EvaluateSystemSupport_Rejects32BitWindows()
    {
        var supported = ChildSessionEnvironmentService.EvaluateSystemSupport(
            is64Bit: false,
            osVersion: new Version(10, 0, 22631),
            allowRemoteConnectionsPolicy: true,
            editionId: "Professional",
            productType: 0x30);

        Assert.False(supported);
    }

    [Fact]
    public void EvaluateSystemSupport_RejectsWindows7AndOlder()
    {
        var supported = ChildSessionEnvironmentService.EvaluateSystemSupport(
            is64Bit: true,
            osVersion: new Version(6, 1, 7601),
            allowRemoteConnectionsPolicy: true,
            editionId: "Professional",
            productType: 0x30);

        Assert.False(supported);
    }

    [Fact]
    public void EvaluateSystemSupport_UsesRemoteConnectionsPolicyWhenAvailable()
    {
        var win11 = new Version(10, 0, 22631);

        Assert.False(ChildSessionEnvironmentService.EvaluateSystemSupport(
            is64Bit: true,
            osVersion: win11,
            allowRemoteConnectionsPolicy: false,
            editionId: "Core",
            productType: 0x65));

        Assert.True(ChildSessionEnvironmentService.EvaluateSystemSupport(
            is64Bit: true,
            osVersion: win11,
            allowRemoteConnectionsPolicy: true,
            editionId: "Professional",
            productType: 0x30));
    }

    [Theory]
    [InlineData("Core", 0x65u)]
    [InlineData("CoreSingleLanguage", 0x64u)]
    [InlineData("CoreCountrySpecific", 0x63u)]
    [InlineData("CoreN", 0x62u)]
    [InlineData("Cloud", 0xB2u)]
    [InlineData("HomePremium", 0x03u)]
    [InlineData("Starter", 0x0Bu)]
    public void EvaluateSystemSupport_FallbackRejectsHomeAndCoreEditions(string editionId, uint productType)
    {
        var win11 = new Version(10, 0, 22631);

        Assert.False(ChildSessionEnvironmentService.EvaluateSystemSupport(
            is64Bit: true,
            osVersion: win11,
            allowRemoteConnectionsPolicy: null,
            editionId: editionId,
            productType: productType));

        // Even if productType is unavailable, EditionID fallback still rejects Home/Core.
        Assert.False(ChildSessionEnvironmentService.EvaluateSystemSupport(
            is64Bit: true,
            osVersion: win11,
            allowRemoteConnectionsPolicy: null,
            editionId: editionId,
            productType: null));
    }

    [Theory]
    [InlineData("Professional", 0x30u)]
    [InlineData("Enterprise", 0x04u)]
    [InlineData("Education", 0x79u)]
    [InlineData("ProfessionalWorkstation", 0xA1u)]
    [InlineData("ServerStandard", 0x07u)]
    public void EvaluateSystemSupport_FallbackAllowsProEnterpriseEducationServer(string editionId, uint productType)
    {
        var win11 = new Version(10, 0, 22631);

        Assert.True(ChildSessionEnvironmentService.EvaluateSystemSupport(
            is64Bit: true,
            osVersion: win11,
            allowRemoteConnectionsPolicy: null,
            editionId: editionId,
            productType: productType));
    }

    [Fact]
    public void EnvironmentStatus_IsNotReadyWhenSystemVersionUnsupported()
    {
        var status = new ChildSessionEnvironmentStatus
        {
            IsWindows64Bit = true,
            IsSystemVersionSupported = false,
            SystemVersionDisplay = "Windows 11 Home",
            IsChildSessionsEnabled = true,
            IsTermServiceRunning = true,
            IsScheduleServiceRunning = true
        };

        Assert.False(status.IsReady);
    }

    [Fact]
    public void CheckSystemSupport_ReportsCurrentMachineWithoutThrowing()
    {
        var support = ChildSessionEnvironmentService.CheckSystemSupport();
        Assert.False(string.IsNullOrWhiteSpace(support.OsDisplayName));
    }
}
