using System.Xml.Linq;
using PlcOpenXml.Toolkit.Model;
using PlcOpenXml.Toolkit.PlcOpen;
using Xunit;

namespace PlcOpenXml.Toolkit.Tests;

public sealed class PlcOpenXmlParserTests
{
    private const string ComplexProjectXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <project xmlns="http://www.plcopen.org/xml/tc6_0200">
          <fileHeader companyName="" productName="Machine Expert Logic Builder" productVersion="V20.2.7.0" creationDateTime="2026-03-01T10:00:00" />
          <contentHeader name="PackagingCell" version="1.0.0.0" modificationDateTime="2026-03-02T11:00:00" author="AutomationEng">
            <coordinateInfo>
              <fbd><scaling x="1" y="1" /></fbd>
              <ld><scaling x="1" y="1" /></ld>
              <sfc><scaling x="1" y="1" /></sfc>
            </coordinateInfo>
          </contentHeader>
          <types>
            <dataTypes>
              <dataType name="E_ValveMode">
                <baseType>
                  <enum>
                    <values>
                      <value name="MANUAL" value="0" />
                      <value name="AUTO" value="1" />
                    </values>
                  </enum>
                </baseType>
              </dataType>
              <dataType name="ST_ValveConfig">
                <baseType>
                  <struct>
                    <variable name="eMode">
                      <type><derived name="E_ValveMode" /></type>
                      <initialValue><simpleValue value="E_ValveMode.AUTO" /></initialValue>
                    </variable>
                    <variable name="tOpenTimeout">
                      <type><TIME /></type>
                      <initialValue><simpleValue value="TIME#2s" /></initialValue>
                    </variable>
                    <variable name="aCalibration">
                      <type>
                        <array>
                          <dimension lower="0" upper="3" />
                          <baseType><REAL /></baseType>
                        </array>
                      </type>
                    </variable>
                  </struct>
                </baseType>
              </dataType>
            </dataTypes>
            <pous>
              <pou name="FB_Valve" pouType="functionBlock">
                <interface>
                  <inputVars>
                    <variable name="xCmdOpen"><type><BOOL /></type></variable>
                    <variable name="stCfg"><type><derived name="ST_ValveConfig" /></type></variable>
                  </inputVars>
                  <outputVars>
                    <variable name="xCoil"><type><BOOL /></type></variable>
                  </outputVars>
                  <localVars retain="true">
                    <variable name="udiOpenCycles"><type><UDINT /></type></variable>
                  </localVars>
                </interface>
                <actions>
                  <action name="ACT_Reset">
                    <body>
                      <ST><xhtml xmlns="http://www.w3.org/1999/xhtml">udiOpenCycles := 0;</xhtml></ST>
                    </body>
                  </action>
                </actions>
                <body>
                  <ST><xhtml xmlns="http://www.w3.org/1999/xhtml">xCoil := xCmdOpen;</xhtml></ST>
                </body>
                <addData>
                  <data name="http://www.3s-software.com/plcopenxml/method" handleUnknown="implementation">
                    <Method name="IsTimedOut">
                      <interface>
                        <returnType><BOOL /></returnType>
                        <inputVars>
                          <variable name="tElapsed"><type><TIME /></type></variable>
                        </inputVars>
                      </interface>
                      <body>
                        <ST><xhtml xmlns="http://www.w3.org/1999/xhtml">IsTimedOut := tElapsed &gt; stCfg.tOpenTimeout;</xhtml></ST>
                      </body>
                    </Method>
                  </data>
                  <data name="http://www.3s-software.com/plcopenxml/objectid" handleUnknown="discard">
                    <ObjectId>aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa</ObjectId>
                  </data>
                </addData>
              </pou>
            </pous>
          </types>
          <instances>
            <configurations />
          </instances>
          <addData>
            <data name="http://www.3s-software.com/plcopenxml/application" handleUnknown="implementation">
              <resource name="Application">
                <globalVars name="GVL_Main">
                  <variable name="xSafetyOk" address="%IX0.0"><type><BOOL /></type></variable>
                  <addData>
                    <data name="http://www.3s-software.com/plcopenxml/mixedattrsvarlist" handleUnknown="implementation">
                      <MixedAttrsVarList>
                        <globalVars name="GVL_Main" retain="true" persistent="true">
                          <variable name="rTotalHours" address="%MD10"><type><REAL /></type></variable>
                        </globalVars>
                      </MixedAttrsVarList>
                    </data>
                    <data name="http://www.3s-software.com/plcopenxml/attributes" handleUnknown="implementation">
                      <Attributes>
                        <Attribute Name="qualified_only" Value="" />
                      </Attributes>
                    </data>
                  </addData>
                </globalVars>
                <addData>
                  <data name="http://www.3s-software.com/plcopenxml/pou" handleUnknown="implementation">
                    <pou name="PRG_Cell" pouType="program">
                      <interface>
                        <localVars>
                          <variable name="fbInletValve"><type><derived name="FB_Valve" /></type></variable>
                        </localVars>
                      </interface>
                      <body>
                        <ST><xhtml xmlns="http://www.w3.org/1999/xhtml">fbInletValve(xCmdOpen := GVL_Main.xSafetyOk);</xhtml></ST>
                      </body>
                    </pou>
                  </data>
                </addData>
              </resource>
            </data>
          </addData>
        </project>
        """;

    [Fact]
    public void ParseXml_ExtractsTypesApplicationPousGvlsMixedAttrsActionsAndMethods()
    {
        var doc = PlcOpenXmlParser.ParseXml(ComplexProjectXml);

        Assert.Equal("PackagingCell", doc.ProjectName);
        Assert.True(doc.HasApplicationShell);

        // DataTypes
        Assert.Equal(2, doc.DataTypes.Count);
        var st = Assert.Single(doc.DataTypes, d => d.Name == "ST_ValveConfig");
        Assert.Equal(DataTypeKind.Struct, st.Kind);
        Assert.Contains(st.Fields, f => f.Name == "aCalibration" && f.DataType == "ARRAY[0..3] OF REAL");

        // POUs from both <types>/<pous> and 3S <Application>/<resource>/<addData>
        Assert.Equal(2, doc.Pous.Count);
        var fb = Assert.Single(doc.Pous, p => p.Name == "FB_Valve");
        Assert.Equal(PouKind.FunctionBlock, fb.Kind);
        Assert.Equal(PouLanguage.ST, fb.Language);
        Assert.Contains(fb.Variables, v => v.Name == "udiOpenCycles" && v.IsRetain);
        var act = Assert.Single(fb.Actions);
        Assert.Equal("ACT_Reset", act.Name);
        Assert.Contains("udiOpenCycles := 0;", act.BodyText);

        var method = Assert.Single(fb.Methods);
        Assert.Equal("IsTimedOut", method.Name);
        Assert.Equal("BOOL", method.ReturnType);
        Assert.Contains("tElapsed > stCfg.tOpenTimeout", method.BodyText);

        var prg = Assert.Single(doc.Pous, p => p.Name == "PRG_Cell");
        Assert.Equal("application", prg.SourceLocation);

        // GVL including nested MixedAttrsVarList RETAIN PERSISTENT variables
        var gvl = Assert.Single(doc.GlobalVariableLists);
        Assert.Equal("GVL_Main", gvl.Name);
        Assert.True(gvl.IsQualifiedOnly);
        Assert.Equal(2, gvl.Variables.Count);
        var retained = Assert.Single(gvl.Variables, v => v.Name == "rTotalHours");
        Assert.True(retained.IsRetain);
        Assert.True(retained.IsPersistent);
        Assert.Equal("%MD10", retained.Address);
    }

    [Fact]
    public void SurgicalBlockExtractor_StripsApplicationShellAutoIncludesDerivedDutsAndStripsObjectIds()
    {
        var xdoc = XDocument.Parse(ComplexProjectXml, LoadOptions.PreserveWhitespace);

        var result = SurgicalBlockExtractor.Extract(xdoc, new BlockExtractionOptions
        {
            PouNames = ["FB_Valve"],
            GlobalVariableListNames = ["GVL_Main"],
            IncludeReferencedDataTypes = true,
            StripObjectIds = true,
            PackageName = "ValveBlocksOnly"
        });

        Assert.Single(result.ExtractedPous, "FB_Valve");
        // Transitive dependency resolution: FB_Valve -> ST_ValveConfig -> E_ValveMode
        Assert.Contains("ST_ValveConfig", result.AutoIncludedDataTypes);
        Assert.Contains("E_ValveMode", result.AutoIncludedDataTypes);
        Assert.Single(result.ExtractedGlobalVariableLists, "GVL_Main");
        Assert.Equal(1, result.StrippedObjectIdCount);
        Assert.Empty(result.UnmatchedFilters);

        // Round-trip verify: extracted document has NO <Application> shell and parses cleanly
        var reparsed = PlcOpenXmlParser.Parse(result.Document);
        Assert.Equal("ValveBlocksOnly", reparsed.ProjectName);
        Assert.False(reparsed.HasApplicationShell);
        Assert.Single(reparsed.Pous, p => p.Name == "FB_Valve");
        Assert.Equal(2, reparsed.DataTypes.Count);
        Assert.Single(reparsed.GlobalVariableLists, g => g.Name == "GVL_Main");
    }

    [Fact]
    public void SurgicalBlockExtractor_SupportsWildcardsAndReportsUnmatchedFilters()
    {
        var xdoc = XDocument.Parse(ComplexProjectXml);

        var result = SurgicalBlockExtractor.Extract(xdoc, new BlockExtractionOptions
        {
            PouNames = ["PRG_*", "FB_DoesNotExist"],
            IncludeReferencedDataTypes = false
        });

        Assert.Single(result.ExtractedPous, "PRG_Cell");
        Assert.Single(result.UnmatchedFilters, "FB_DoesNotExist");
        Assert.Empty(result.ExtractedDataTypes);
    }
}
