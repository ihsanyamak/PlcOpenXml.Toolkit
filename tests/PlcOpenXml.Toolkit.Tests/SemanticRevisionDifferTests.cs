using PlcOpenXml.Toolkit.PlcOpen;
using Xunit;

namespace PlcOpenXml.Toolkit.Tests;

public sealed class SemanticRevisionDifferTests
{
    private const string BaselineXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <project xmlns="http://www.plcopen.org/xml/tc6_0200">
          <fileHeader companyName="" productName="CODESYS" productVersion="3.5" creationDateTime="2026-01-01T00:00:00" />
          <contentHeader name="PlantRev1" modificationDateTime="2026-01-01T00:00:00" author="A" />
          <types>
            <dataTypes>
              <dataType name="ST_Drive">
                <baseType>
                  <struct>
                    <variable name="rMaxHz"><type><REAL /></type><initialValue><simpleValue value="50.0" /></initialValue></variable>
                  </struct>
                </baseType>
              </dataType>
            </dataTypes>
            <pous>
              <pou name="FB_Motor" pouType="functionBlock">
                <interface>
                  <inputVars>
                    <variable name="xRun"><type><BOOL /></type></variable>
                  </inputVars>
                  <outputVars>
                    <variable name="xOut"><type><BOOL /></type></variable>
                  </outputVars>
                </interface>
                <body>
                  <ST><xhtml xmlns="http://www.w3.org/1999/xhtml">xOut := xRun;</xhtml></ST>
                </body>
                <addData>
                  <data name="http://www.3s-software.com/plcopenxml/objectid" handleUnknown="discard">
                    <ObjectId>11111111-1111-1111-1111-111111111111</ObjectId>
                  </data>
                </addData>
              </pou>
            </pous>
          </types>
        </project>
        """;

    [Fact]
    public void Compare_IgnoresTimestampsObjectIdsAndXmlWhitespaceNoise()
    {
        string noisyTarget = BaselineXml
            .Replace("2026-01-01T00:00:00", "2026-09-19T18:45:12")
            .Replace("11111111-1111-1111-1111-111111111111", "99999999-8888-7777-6666-555555555555")
            .Replace("author=\"A\"", "author=\"B\"");

        var baseDoc = PlcOpenXmlParser.ParseXml(BaselineXml);
        var targetDoc = PlcOpenXmlParser.ParseXml(noisyTarget);

        var diff = SemanticRevisionDiffer.Compare(baseDoc, targetDoc);

        Assert.False(diff.HasSemanticChanges);
        Assert.Empty(diff.PouDiffs);
        Assert.Empty(diff.DataTypeDiffs);
        Assert.Empty(diff.GlobalVariableListDiffs);
        Assert.Contains("No semantic changes detected", diff.ToMarkdown());
    }

    [Fact]
    public void Compare_DetectsDataTypeFieldChangesPouSignatureChangesAndStLineHunks()
    {
        string modifiedTarget = BaselineXml
            .Replace("PlantRev1", "PlantRev2")
            .Replace("value=\"50.0\"", "value=\"60.0\"")
            .Replace("<variable name=\"xRun\"><type><BOOL /></type></variable>",
                "<variable name=\"xRun\"><type><BOOL /></type></variable>\n<variable name=\"xSafetyOk\"><type><BOOL /></type></variable>")
            .Replace("xOut := xRun;", "xOut := xRun AND xSafetyOk;");

        var baseDoc = PlcOpenXmlParser.ParseXml(BaselineXml);
        var targetDoc = PlcOpenXmlParser.ParseXml(modifiedTarget);

        var diff = SemanticRevisionDiffer.Compare(baseDoc, targetDoc);

        Assert.True(diff.HasSemanticChanges);

        var dtDiff = Assert.Single(diff.DataTypeDiffs);
        Assert.Equal("ST_Drive", dtDiff.Name);
        Assert.Equal(ChangeStatus.Modified, dtDiff.Status);
        Assert.Single(dtDiff.FieldChanges, c => c.Name == "rMaxHz" && c.Status == ChangeStatus.Modified);

        var pouDiff = Assert.Single(diff.PouDiffs);
        Assert.Equal("FB_Motor", pouDiff.Name);
        Assert.Single(pouDiff.VariableChanges, c => c.Name == "xSafetyOk" && c.Status == ChangeStatus.Added);

        var hunk = Assert.Single(pouDiff.BodyHunks);
        Assert.Contains(hunk.Lines, l => l.Kind == LineDiffKind.Removed && l.Text.Contains("xOut := xRun;"));
        Assert.Contains(hunk.Lines, l => l.Kind == LineDiffKind.Added && l.Text.Contains("xOut := xRun AND xSafetyOk;"));

        string md = diff.ToMarkdown();
        Assert.Contains("```diff", md);
        Assert.Contains("+xOut := xRun AND xSafetyOk;", md);

        string json = diff.ToJson();
        Assert.Contains("\"FB_Motor\"", json);
    }
}
