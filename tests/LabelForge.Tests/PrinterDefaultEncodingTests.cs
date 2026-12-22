using LabelForge.Core.Checks;
using LabelForge.Core.Io;
using LabelForge.Core.Model;
using LabelForge.Core.Rendering;
using LabelForge.Core.Zpl;

namespace LabelForge.Tests;

/// <summary>
/// Labels that state no ^CI print in the printer's own code page 850, and the system that
/// fills their markers may write ^FH escapes into the value. Both are facts about the file
/// that an import must carry through, because neither shows on the canvas when it is lost.
/// </summary>
public sealed class PrinterDefaultEncodingTests
{
    private static string Regenerate(string zpl) =>
        new ZplGenerator().Generate(ZplDocumentImport.FromZpl(zpl, dpmm: 8).Document);

    private static string Label(string field, string international = "") =>
        $"^XA{international}^PW400^LL200^FO20,20^A0N,30,30{field}^FS^XZ";

    [Fact]
    public void ALabelWithNoCiStaysInThePrintersCodePage()
    {
        string zpl = Regenerate(Label("^FH_^FDValida_87_C6o"));

        Assert.Contains("^CI0", zpl);
        Assert.DoesNotContain("^CI28", zpl);
        Assert.Contains("^FH_^FDValida_87_C6o^FS", zpl);
        Assert.All(zpl, c => Assert.True(c < 128, $"unescaped '{c}'"));
        Assert.Equal(zpl, Regenerate(zpl));
    }

    [Fact]
    public void AnAccentTypedDirectlyWithNoCiIsWrittenAsTheByteThePrinterReads()
    {
        Assert.Contains("^FH_^FDP_C6o^FS", Regenerate(Label("^FDPão")));
    }

    [Fact]
    public void ACiStatedInASetupBlockStillHoldsInTheLabelAfterIt()
    {
        string zpl = Regenerate("^XA^CI28^XZ" + Label("^FDPão"));

        Assert.Contains("^CI28", zpl);
        Assert.Contains("^FDPão^FS", zpl);
    }

    [Fact]
    public void TextThePrintersCodePageCannotHoldKeepsUtf8()
    {
        // Nothing prints this label correctly without Unicode, so an escape in code page
        // 850 is not available to preserve.
        string zpl = Regenerate(Label("^FDPreço € 5"));

        Assert.Contains("^CI28", zpl);
        Assert.Contains("Preço € 5", zpl);
    }

    [Theory]
    [InlineData("^FH^FD##PRODUTO##", "^FH_^FD##PRODUTO##^FS")]
    [InlineData("^FH_^FDLote: ##LOTE_1##", "^FH_^FDLote: ##LOTE_1##^FS")]
    [InlineData("^FH\\^FD##PRODUTO##", "^FH\\^FD##PRODUTO##^FS")]
    [InlineData("^FH\\^FDA_B \\87 ##PRODUTO##", "^FH\\^FDA_B \\87 ##PRODUTO##^FS")]
    [InlineData("^FD##PRODUTO##", "^FD##PRODUTO##^FS")]
    public void TheHexIndicatorOfAMarkerFieldSurvivesTheRoundTrip(string field, string expected)
    {
        string zpl = Regenerate(Label(field));

        Assert.Contains("30,30" + expected, zpl);
        Assert.Equal(zpl, Regenerate(zpl));
    }

    [Theory]
    [InlineData("^BCN,80,Y,N,N")]
    [InlineData("^BXN,5,200")]
    [InlineData("^B7N,8,2")]
    public void TheHexIndicatorSurvivesOnSymbolsToo(string symbol)
    {
        string zpl = Regenerate($"^XA^PW400^LL200^FO20,20{symbol}^FH^FD##CODIGO##^FS^XZ");

        Assert.Contains("^FH_^FD##CODIGO##^FS", zpl);
    }

    [Fact]
    public void AQrFieldKeepsItsIndicatorInFrontOfTheModeSwitch()
    {
        string zpl = Regenerate("^XA^PW400^LL200^FO20,20^BQN,2,4^FH^FDMA,##CODIGO##^FS^XZ");

        Assert.Contains("^FH_^FDMA,##CODIGO##^FS", zpl);
    }

    [Fact]
    public void AnIndicatorTheDataMatrixEscapeAlreadyUsesIsReported()
    {
        ZplDocumentImportResult import = ZplDocumentImport.FromZpl(
            "^XA^PW400^LL200^FO20,20^BXN,5,200,,,,~^FH_^FD~1##CODIGO##^FS^XZ", dpmm: 8);

        Assert.Contains(import.Warnings, w => w.Contains("^FH_", StringComparison.Ordinal));
        Assert.DoesNotContain("^FH_", new ZplGenerator().Generate(import.Document));
    }

    [Fact]
    public void AFieldWithNoMarkerCarriesNoIndicatorOfItsOwn()
    {
        LabelDocument document = ZplDocumentImport.FromZpl(Label("^FH^FDPlain"), dpmm: 8).Document;

        Assert.Null(document.Elements[0].FieldHexIndicator);
        Assert.DoesNotContain("FieldHexIndicator", LabelDocumentJson.Serialize(document));
    }

    [Fact]
    public void TheIndicatorSurvivesSavingAndReopeningTheLabel()
    {
        LabelDocument document = ZplDocumentImport.FromZpl(Label("^FH\\^FD##PRODUTO##"), dpmm: 8).Document;
        LabelDocument reopened = LabelDocumentJson.Deserialize(LabelDocumentJson.Serialize(document));

        Assert.Contains("^FH\\^FD##PRODUTO##^FS", new ZplGenerator().Generate(reopened));
    }

    [Theory]
    [InlineData("")]
    [InlineData("^CI0")]
    [InlineData("^CI13")]
    public void AnAccentTypedDirectlyIsReportedWithTheEscapeThatFixesIt(string international)
    {
        ZplEncodingIssue issue = Assert.Single(
            ZplEncodingChecks.Find("// Ação\n" + Label("^FDPão ##AÇÃO## caça", international)));

        Assert.Equal("ã, ç", issue.Characters);
        Assert.Equal("ã = _C6, ç = _87", issue.Escapes);
        Assert.Equal(850, issue.CodePage);
        Assert.Equal(2, issue.Field.Line);
    }

    [Fact]
    public void UnderCi27TheEscapeIsTheOneThatCodePageUses()
    {
        ZplEncodingIssue issue = Assert.Single(ZplEncodingChecks.Find(Label("^FDPão", "^CI27")));

        Assert.Equal(1252, issue.CodePage);
        Assert.Equal("ã = _E3", issue.Escapes);
    }

    [Theory]
    [InlineData("^FDPão", "^CI28")]
    [InlineData("^FH_^FDP_C6o", "")]
    [InlineData("^FD##AÇÃO##", "")]
    [InlineData("^FDPlain", "")]
    public void TextThePrinterReadsCorrectlyIsNotReported(string field, string international) =>
        Assert.Empty(ZplEncodingChecks.Find(Label(field, international)));

    [Fact]
    public void ACharacterWithNoEscapeIsReportedWithoutInventingOne()
    {
        ZplEncodingIssue issue = Assert.Single(ZplEncodingChecks.Find(Label("^FD€")));

        Assert.Equal("€", issue.Characters);
        Assert.Equal(string.Empty, issue.Escapes);
    }

    [Fact]
    public void TheIndicatorAlreadyInForceIsTheOneSuggested()
    {
        ZplEncodingIssue issue = Assert.Single(ZplEncodingChecks.Find(Label("^FH\\^FDPão")));

        Assert.Equal("ã = \\C6", issue.Escapes);
    }

    [Fact]
    public void TheRawZplReportNamesTheProblem()
    {
        LabelFinding finding = Assert.Single(
            ZplChecks.Run(Label("^FDPão"), renderer: new BinaryKitsRenderer()).Findings,
            f => f.Code == FindingCodes.EncodingMismatch);

        Assert.Equal(FindingSeverity.Warning, finding.Severity);
        Assert.Contains("_C6", finding.Message);
    }
}
