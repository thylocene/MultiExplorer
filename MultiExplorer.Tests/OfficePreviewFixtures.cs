using System.IO.Compression;
using System.Text;

namespace MultiExplorer.Tests;

internal static class OfficePreviewFixtures
{
    internal static async Task WriteAsync(string path, string type)
    {
        Dictionary<string, string> parts = type switch
        {
            "docx" => Word(), "xlsx" => Spreadsheet(), "pptx" => Presentation(),
            "odt" or "ods" or "odp" or "odg" => OpenDocument(type),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach ((string name, string content) in parts)
        {
            CompressionLevel compression = name == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
            using var writer = new StreamWriter(archive.CreateEntry(name, compression).Open(), new UTF8Encoding(false));
            await writer.WriteAsync(content);
        }
    }

    private static Dictionary<string, string> OpenDocument(string type)
    {
        const string frame = """
            <draw:frame draw:name="Title" svg:x="1cm" svg:y="1cm" svg:width="18cm" svg:height="3cm"><draw:text-box><text:p>{0}</text:p></draw:text-box></draw:frame>
            """;
        (string kind, string body) = type switch
        {
            "odt" => ("text", "<office:text><text:p>Independent OpenDocument text preview</text:p></office:text>"),
            "ods" => ("spreadsheet", "<office:spreadsheet><table:table table:name=\"Results\"><table:table-row><table:table-cell office:value-type=\"string\"><text:p>Independent OpenDocument spreadsheet preview</text:p></table:table-cell></table:table-row></table:table></office:spreadsheet>"),
            "odp" => ("presentation", "<office:presentation><draw:page draw:name=\"Slide1\" draw:master-page-name=\"Default\">" + string.Format(frame, "Independent OpenDocument presentation preview") + "</draw:page></office:presentation>"),
            "odg" => ("graphics", "<office:drawing><draw:page draw:name=\"Page1\" draw:master-page-name=\"Default\">" + string.Format(frame, "Independent OpenDocument drawing preview") + "</draw:page></office:drawing>"),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };
        const string namespaces = """
            xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0" xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0" xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0" xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0" xmlns:svg="urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0" xmlns:style="urn:oasis:names:tc:opendocument:xmlns:style:1.0" xmlns:fo="urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0"
            """;
        string mime = "application/vnd.oasis.opendocument." + kind;
        return new()
        {
            ["mimetype"] = mime,
            ["content.xml"] = $"""<office:document-content {namespaces} office:version="1.3"><office:body>{body}</office:body></office:document-content>""",
            ["styles.xml"] = $"""
                <office:document-styles {namespaces} office:version="1.3"><office:styles><style:default-style style:family="paragraph"><style:text-properties fo:font-size="14pt" fo:color="#000000"/></style:default-style></office:styles><office:automatic-styles><style:page-layout style:name="PageLayout"><style:page-layout-properties fo:page-width="21cm" fo:page-height="29.7cm" fo:margin="1cm"/></style:page-layout></office:automatic-styles><office:master-styles><style:master-page style:name="Default" style:page-layout-name="PageLayout"/></office:master-styles></office:document-styles>
                """,
            ["META-INF/manifest.xml"] = $"""
                <manifest:manifest xmlns:manifest="urn:oasis:names:tc:opendocument:xmlns:manifest:1.0" manifest:version="1.3"><manifest:file-entry manifest:full-path="/" manifest:media-type="{mime}"/><manifest:file-entry manifest:full-path="content.xml" manifest:media-type="text/xml"/><manifest:file-entry manifest:full-path="styles.xml" manifest:media-type="text/xml"/></manifest:manifest>
                """,
        };
    }

    private const string Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string OfficeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static string Root(string part) => $"<Relationships xmlns=\"{Relationships}\"><Relationship Id=\"rId1\" Type=\"{OfficeRelationships}/officeDocument\" Target=\"{part}\"/></Relationships>";
    private static string Types(string overrides) => "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" + overrides + "</Types>";
    private static string Type(string name, string contentType) => $"<Override PartName=\"/{name}\" ContentType=\"application/vnd.openxmlformats-officedocument.{contentType}+xml\"/>";

    private static Dictionary<string, string> Word() => new()
    {
        ["[Content_Types].xml"] = Types(Type("word/document.xml", "wordprocessingml.document.main")),
        ["_rels/.rels"] = Root("word/document.xml"),
        ["word/document.xml"] = """
        <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
        <w:p><w:r><w:rPr><w:b/><w:sz w:val="32"/></w:rPr><w:t>Independent Word preview</w:t></w:r></w:p>
        <w:p><w:r><w:t>Formatted document rendered without Microsoft Office.</w:t></w:r></w:p>
        <w:tbl><w:tblPr><w:tblW w:w="8000" w:type="dxa"/><w:tblBorders><w:top w:val="single"/><w:bottom w:val="single"/><w:left w:val="single"/><w:right w:val="single"/><w:insideH w:val="single"/><w:insideV w:val="single"/></w:tblBorders></w:tblPr>
        <w:tblGrid><w:gridCol w:w="4000"/><w:gridCol w:w="4000"/></w:tblGrid>
        <w:tr><w:tc><w:p><w:r><w:t>Product</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Quantity</w:t></w:r></w:p></w:tc></w:tr>
        <w:tr><w:tc><w:p><w:r><w:t>Preview sample</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>42</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
        <w:sectPr><w:pgSz w:w="12240" w:h="15840"/><w:pgMar w:top="720" w:right="720" w:bottom="720" w:left="720"/></w:sectPr>
        </w:body></w:document>
        """,
    };

    private static Dictionary<string, string> Spreadsheet() => new()
    {
        ["[Content_Types].xml"] = Types(Type("xl/workbook.xml", "spreadsheetml.sheet.main") + Type("xl/worksheets/sheet1.xml", "spreadsheetml.worksheet")),
        ["_rels/.rels"] = Root("xl/workbook.xml"),
        ["xl/workbook.xml"] = $"<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"{OfficeRelationships}\"><sheets><sheet name=\"Results\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>",
        ["xl/_rels/workbook.xml.rels"] = $"<Relationships xmlns=\"{Relationships}\"><Relationship Id=\"rId1\" Type=\"{OfficeRelationships}/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>",
        ["xl/worksheets/sheet1.xml"] = """
        <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><cols><col min="1" max="1" width="38" customWidth="1"/><col min="2" max="3" width="18" customWidth="1"/></cols><sheetData>
        <row r="1"><c r="A1" t="inlineStr"><is><t>Independent Excel preview</t></is></c></row>
        <row r="2"><c r="A2" t="inlineStr"><is><t>Price</t></is></c><c r="B2" t="inlineStr"><is><t>Quantity</t></is></c><c r="C2" t="inlineStr"><is><t>Total</t></is></c></row>
        <row r="3"><c r="A3"><v>12.5</v></c><c r="B3"><v>4</v></c><c r="C3"><f>A3*B3</f><v>50</v></c></row>
        </sheetData><pageMargins left="0.5" right="0.5" top="0.5" bottom="0.5" header="0.3" footer="0.3"/></worksheet>
        """,
    };

    private static Dictionary<string, string> Presentation()
    {
        const string p = "http://schemas.openxmlformats.org/presentationml/2006/main";
        const string a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        const string group = "<p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"0\" cy=\"0\"/></a:xfrm></p:grpSpPr>";
        return new()
        {
            ["[Content_Types].xml"] = Types(Type("ppt/presentation.xml", "presentationml.presentation.main") + Type("ppt/slides/slide1.xml", "presentationml.slide") + Type("ppt/slideLayouts/slideLayout1.xml", "presentationml.slideLayout") + Type("ppt/slideMasters/slideMaster1.xml", "presentationml.slideMaster")),
            ["_rels/.rels"] = Root("ppt/presentation.xml"),
            ["ppt/presentation.xml"] = $"<p:presentation xmlns:p=\"{p}\" xmlns:r=\"{OfficeRelationships}\"><p:sldMasterIdLst><p:sldMasterId id=\"2147483648\" r:id=\"rId1\"/></p:sldMasterIdLst><p:sldIdLst><p:sldId id=\"256\" r:id=\"rId2\"/></p:sldIdLst><p:sldSz cx=\"9144000\" cy=\"6858000\"/><p:notesSz cx=\"6858000\" cy=\"9144000\"/></p:presentation>",
            ["ppt/_rels/presentation.xml.rels"] = $"<Relationships xmlns=\"{Relationships}\"><Relationship Id=\"rId1\" Type=\"{OfficeRelationships}/slideMaster\" Target=\"slideMasters/slideMaster1.xml\"/><Relationship Id=\"rId2\" Type=\"{OfficeRelationships}/slide\" Target=\"slides/slide1.xml\"/></Relationships>",
            ["ppt/slides/slide1.xml"] = $"<p:sld xmlns:p=\"{p}\" xmlns:a=\"{a}\"><p:cSld><p:spTree>{group}<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Title\"/><p:cNvSpPr txBox=\"1\"/><p:nvPr/></p:nvSpPr><p:spPr><a:xfrm><a:off x=\"914400\" y=\"914400\"/><a:ext cx=\"7315200\" cy=\"1828800\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></p:spPr><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:rPr lang=\"en-US\" sz=\"2800\" b=\"1\"><a:solidFill><a:srgbClr val=\"164A7B\"/></a:solidFill><a:latin typeface=\"Arial\"/></a:rPr><a:t>Independent PowerPoint preview</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sld>",
            ["ppt/slides/_rels/slide1.xml.rels"] = $"<Relationships xmlns=\"{Relationships}\"><Relationship Id=\"rId1\" Type=\"{OfficeRelationships}/slideLayout\" Target=\"../slideLayouts/slideLayout1.xml\"/></Relationships>",
            ["ppt/slideLayouts/slideLayout1.xml"] = $"<p:sldLayout xmlns:p=\"{p}\" xmlns:a=\"{a}\" type=\"blank\" preserve=\"1\"><p:cSld name=\"Blank\"><p:spTree>{group}</p:spTree></p:cSld><p:clrMapOvr><a:masterClrMapping/></p:clrMapOvr></p:sldLayout>",
            ["ppt/slideLayouts/_rels/slideLayout1.xml.rels"] = $"<Relationships xmlns=\"{Relationships}\"><Relationship Id=\"rId1\" Type=\"{OfficeRelationships}/slideMaster\" Target=\"../slideMasters/slideMaster1.xml\"/></Relationships>",
            ["ppt/slideMasters/slideMaster1.xml"] = $"<p:sldMaster xmlns:p=\"{p}\" xmlns:a=\"{a}\" xmlns:r=\"{OfficeRelationships}\"><p:cSld><p:spTree>{group}</p:spTree></p:cSld><p:clrMap bg1=\"lt1\" tx1=\"dk1\" bg2=\"lt2\" tx2=\"dk2\" accent1=\"accent1\" accent2=\"accent2\" accent3=\"accent3\" accent4=\"accent4\" accent5=\"accent5\" accent6=\"accent6\" hlink=\"hlink\" folHlink=\"folHlink\"/><p:sldLayoutIdLst><p:sldLayoutId id=\"2147483649\" r:id=\"rId1\"/></p:sldLayoutIdLst><p:txStyles><p:titleStyle/><p:bodyStyle/><p:otherStyle/></p:txStyles></p:sldMaster>",
            ["ppt/slideMasters/_rels/slideMaster1.xml.rels"] = $"<Relationships xmlns=\"{Relationships}\"><Relationship Id=\"rId1\" Type=\"{OfficeRelationships}/slideLayout\" Target=\"../slideLayouts/slideLayout1.xml\"/></Relationships>",
        };
    }
}
