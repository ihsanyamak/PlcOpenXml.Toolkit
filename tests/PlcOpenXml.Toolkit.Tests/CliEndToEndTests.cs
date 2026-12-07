using PlcOpenXml.Cli;
using Xunit;

namespace PlcOpenXml.Toolkit.Tests;

public sealed class CliEndToEndTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public void Cli_InspectExtractDiffAuditAndUnityValidateWorkEndToEndOnSamples()
    {
        string samplesDir = Path.Combine(RepoRoot, "samples");
        string r01 = Path.Combine(samplesDir, "conveyor_r01.xml");
        string r02 = Path.Combine(samplesDir, "conveyor_r02.xml");
        string hmi = Path.Combine(samplesDir, "hmi_tags.csv");
        string xld = Path.Combine(samplesDir, "motor_interlock.xld");
        string xsy = Path.Combine(samplesDir, "motor_symbols.xsy");

        // 1. inspect
        var (inspectCode, inspectOut, inspectErr) = RunCli("inspect", r01);
        Assert.Equal(0, inspectCode);
        Assert.Empty(inspectErr);
        Assert.Contains("ConveyorLine_R01", inspectOut);
        Assert.Contains("FB_Conveyor", inspectOut);
        Assert.Contains("PRG_Main", inspectOut);

        // 2. extract to temp file
        string extractedPath = Path.Combine(Path.GetTempPath(), $"plcopen_test_{Guid.NewGuid():N}.xml");
        try
        {
            var (extractCode, extractOut, extractErr) = RunCli("extract", r01, extractedPath, "--pou", "FB_Conveyor");
            Assert.Equal(0, extractCode);
            Assert.Empty(extractErr);
            Assert.Contains("auto-included deps: 2", extractOut);
            Assert.True(File.Exists(extractedPath));

            var (reInspectCode, reInspectOut, _) = RunCli("inspect", extractedPath);
            Assert.Equal(0, reInspectCode);
            Assert.Contains("No (standalone blocks)", reInspectOut);
        }
        finally
        {
            if (File.Exists(extractedPath))
                File.Delete(extractedPath);
        }

        // 3. diff R01 -> R02 with --exit-code (expects 2 because semantic changes exist)
        var (diffCode, diffOut, diffErr) = RunCli("diff", r01, r02, "--format", "markdown", "--exit-code");
        Assert.Equal(2, diffCode);
        Assert.Empty(diffErr);
        Assert.Contains("FB_Conveyor", diffOut);
        Assert.Contains("xEmergencyOk", diffOut);

        // 4. audit PLCopenXML + HMI CSV (clean)
        var (auditCode, auditOut, _) = RunCli("audit", r01, "--profile", "codesys", "--hmi", hmi);
        Assert.Equal(0, auditCode);
        Assert.Contains("0 errors", auditOut);
        Assert.Contains("0 issues", auditOut);

        // 5. audit Unity .XSY (clean)
        var (xsyAuditCode, xsyAuditOut, _) = RunCli("audit", xsy);
        Assert.Equal(0, xsyAuditCode);
        Assert.Contains("ModiconWordAddressed", xsyAuditOut);

        // 6. unity-validate .XLD
        var (xldCode, xldOut, xldErr) = RunCli("unity-validate", xld);
        Assert.Equal(0, xldCode);
        Assert.Empty(xldErr);
        Assert.Contains("Grid validation: OK", xldOut);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = CliRunner.Run(args, stdout, stderr);
        return (code, stdout.ToString(), stderr.ToString());
    }
}
