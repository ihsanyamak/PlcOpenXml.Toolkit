using PlcOpenXml.Toolkit.Unity;
using Xunit;

namespace PlcOpenXml.Toolkit.Tests;

public sealed class UnityExchangeTests
{
    [Fact]
    public void UnityXldBuilder_GeneratesValid11ColumnXmlAndRoundTripsThroughParser()
    {
        string xml = new UnityXldBuilder("MotorControl")
            .WithTask("MAST")
            .WithColumns(11)
            .WithHeader("EcoStruxure Control Expert", "MixingLine", "1.2.0")
            .WithTimestamp(new DateTime(2026, 4, 10, 9, 30, 0))
            .AddSeriesRung(
                [
                    new UnityContactCell(UnityContactKind.OpenContact, "I_Field_Ready"),
                    new UnityContactCell(UnityContactKind.ClosedContact, "M_Thermal_Fault")
                ],
                new UnityCoilCell(UnityCoilKind.Coil, "M_Drive_Permissive"))
            .AddSealInRung(
                new UnityContactCell(UnityContactKind.OpenContact, "I_Start_PB"),
                new UnityContactCell(UnityContactKind.OpenContact, "Q_Motor_Run"),
                [
                    new UnityContactCell(UnityContactKind.ClosedContact, "I_Stop_PB"),
                    new UnityContactCell(UnityContactKind.OpenContact, "M_Drive_Permissive")
                ],
                new UnityCoilCell(UnityCoilKind.Coil, "Q_Motor_Run"))
            .AddLine(
                new UnityCompareBlockCell("MW_Speed > 100", Width: 2),
                new UnityHLinkCell(8),
                new UnityCoilCell(UnityCoilKind.SetCoil, "M_HighSpeed_Latch"))
            .BuildXml();

        var parsed = UnityXldParser.ParseXml(xml);
        var issues = UnityXldParser.ValidateGrid(parsed);

        Assert.Empty(issues);
        Assert.Equal("MotorControl", parsed.SectionName);
        Assert.Equal("MAST", parsed.TaskName);
        Assert.Equal(11, parsed.NbColumns);
        Assert.Equal(4, parsed.Lines.Count);
        Assert.Contains("Q_Motor_Run", parsed.ReferencedVariables);
        Assert.Contains("M_HighSpeed_Latch", parsed.ReferencedVariables);
    }

    [Fact]
    public void UnityXldParser_ValidateGridDetectsMalformedColumnWidths()
    {
        const string brokenXld = """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <LDExchangeFile>
              <program>
                <identProgram name="BrokenSection" type="section" task="MAST" />
                <LDSource nbColumns="11">
                  <networkLD>
                    <typeLine>
                      <contact typeContact="openContact" contactVariableName="A" />
                      <HLink nbCells="8" />
                      <coil typeCoil="coil" coilVariableName="B" />
                    </typeLine>
                  </networkLD>
                </LDSource>
              </program>
            </LDExchangeFile>
            """;

        var parsed = UnityXldParser.ParseXml(brokenXld);
        var issues = UnityXldParser.ValidateGrid(parsed);

        var issue = Assert.Single(issues);
        Assert.Equal(1, issue.LineIndex);
        Assert.Equal(11, issue.ExpectedColumns);
        Assert.Equal(10, issue.ActualColumns);
    }

    [Fact]
    public void UnityXsyCodec_RoundTripsXsyXmlAndTabSymbolTable()
    {
        var input = new[]
        {
            new UnityVariable("I_Pump01_RunFb", "EBOOL", "%I0.1.0", "Pump 01 contactor feedback"),
            new UnityVariable("MW_Pump01_Amps", "INT", "%MW120", "Motor current x10", "0"),
            new UnityVariable("MF_Tank_Temp", "REAL", "%MF130", "Tank temperature C", "22.5")
        };

        string xsyXml = UnityXsyCodec.BuildXsyXml(input, "PumpPlant");
        var fromXsy = UnityXsyCodec.ParseXsyXml(xsyXml);

        Assert.Equal(3, fromXsy.Count);
        Assert.Equal("%MF130", fromXsy[2].Address);
        Assert.Equal("22.5", fromXsy[2].InitialValue);

        string tabText = UnityXsyCodec.FormatTabSymbolTable(input);
        var fromTab = UnityXsyCodec.ParseTabSymbolTable(tabText);

        Assert.Equal(3, fromTab.Count);
        Assert.Equal("Pump 01 contactor feedback", fromTab[0].Comment);
        Assert.Equal("%MW120", fromTab[1].Address);
    }
}
