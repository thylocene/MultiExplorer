// GPL-3.0-or-later. Extension hints for the pinned QuickLook renderer.
// Keep in step with the source-derived catalogue in MultiExplorer.Help.html.
namespace MultiExplorer.ViewerHost;

internal static class ViewerPluginHints
{
    private static readonly Dictionary<string, string[]> Formats = new(StringComparer.OrdinalIgnoreCase)
    {
        ["QuickLook.Plugin.ChmViewer"] = ".chm".Split(' '),
        ["QuickLook.Plugin.AppViewer"] = ".aab .apk .appx .appxbundle .ddeb .deb .dmg .hap .ipa .msi .msix .msixbundle .msp .nupkg .rpm .snupkg .wgt .wgtu .apk.1 .hap.1".Split(' '),
        ["QuickLook.Plugin.CertViewer"] = ".cer .certsigningrequest .crt .mobileprovision .p12 .p7s .pem .pfx .pkcs7".Split(' '),
        ["QuickLook.Plugin.CsvViewer"] = ".csv .psv .tsv".Split(' '),
        ["QuickLook.Plugin.DbViewer"] = ".db .db3 .lite .litedb .sdb .sqlite .sqlite3".Split(' '),
        ["QuickLook.Plugin.DumpViewer"] = ".dmp .dump .hdmp .mdmp .minidump".Split(' '),
        ["QuickLook.Plugin.FontViewer"] = ".otf .ttc .ttf .woff .woff2".Split(' '),
        ["QuickLook.Plugin.HtmlViewer"] = ".htm .html .mht .mhtml .url".Split(' '),
        ["QuickLook.Plugin.ImageViewer"] = ".ani .apng .ari .arw .avif .bay .bmp .cap .clip .cr2 .cr3 .crw .cur .dcm .dcr .dcs .dds .dicom .dng .drf .eip .emf .erf .excalidraw .exr .fff .gfi .gfie .gif .hdr .heic .heif .icns .ico .icon .iiq .j2k .jfif .jp2 .jpeg .jpf .jpg .jpm .jpx .jxl .jxr .k25 .kdc .mef .miff .mj2 .mos .mrw .nef .nrw .obm .orf .pbm .pcx .pef .pgm .png .pnm .ppm .psb .psd .ptx .pxn .qoi .r3d .raf .raw .rw2 .rwl .rwz .sr2 .srf .srw .svg .svgz .tga .tif .tiff .wdp .webp .wmf .x3f .xbm .xcf .xpm .dio .drawio .gv .iuml .lottie .plantuml .pu .puml .svga .tgs .wsd".Split(' '),
        ["QuickLook.Plugin.MailViewer"] = ".eml .msg".Split(' '),
        ["QuickLook.Plugin.MarkdownViewer"] = ".apib .markdown .md .mdown .mdtext .mdtxt .mdwn .mdx .mkd .mmd .qmd .rmarkdown .rmd .ad .adoc .asc .asciidoc .ipynb .mermaid .restructuredtext .rst".Split(' '),
        ["QuickLook.Plugin.PEViewer"] = ".ax .bpl .cpl .dll .drv .efi .exe .mui .mun .mz .ocx .scr .sys .tlb .vxd .winmd".Split(' '),
        ["QuickLook.Plugin.PrefetchViewer"] = ".pf".Split(' '),
        ["QuickLook.Plugin.ThumbnailViewer"] = ".cdr .fig .kra .pdn .pip .pix .sketch .xd .xmind".Split(' '),
        ["QuickLook.Plugin.PDFViewer"] = ".pdf".Split(' '),
        ["QuickLook.Plugin.VideoViewer"] = ".aac .avi .flac .flv .m4a .mkv .mov .mp3 .mp4 .ogg .wav .webm .wmv".Split(' '),
        ["QuickLook.Plugin.ArchiveViewer"] = ".7z .asar .bz2 .cb7 .cbr .cbt .cbz .cfb .crx .egg .eif .gz .jar .lz .nupkg .pak .pyz .rar .snupkg .tar .tgz .vsix .whl .xz .zip .qlplugin".Split(' '),
        ["QuickLook.Plugin.HelixViewer"] = ".3ds .3mf .blend .dae .dxf .fbx .glb .gltf .lwo .obj .pcd .ply .stl".Split(' '),
        ["QuickLook.Plugin.TextViewer"] = ".ada .adb .addin .ads .ahk .as .ascx .ashrc .asm .ass .atg .atom .axaml .axml .bas .bash_login .bash_logout .bash_profile .bashrc .bat .boo .booproj .bpmn .build .c .cc .ceylon .cfg .cjs .ck .cl .clang-format .clj .cmake .cmd .cnf .coffee .conf .config .cpp .cpt .cs .csh .cshtml .csl .csproj .css .ctp .cu .cuh .cursorignore .cxx .d .dart .dashrc .diff .disco .dof .dos .dotsettings .dpr .dsql .e .editorconfig .env .erl .es6 .ex .exs .f03 .f90 .f95 .fal .fan .fish .fs .fsi .fsscript .fsx .fx .g .g3 .g4 .gc .gd .gitattributes .gitconfig .gitignore .gitmodules .go .gql .gqls .graphql .groovy .gui .h .hh .hip .hlean .hlsl .hosts .hpp .hrl .hs .hta .http .hx .hxx .icn .ilc .ilproj .inf .ini .ino .io .isl .ison .iss .jav .java .jl .js .json .jsonc .jsonl .jsonld .jsx .kix .kql .krc .kshrc .kt .kts .lang .lean .less .lhs .lisp .litcoffee .log .lrc .lsp .lua .m .m3u .m3u8 .mak .makefile .man .manifest .map .me .mjs .mk .mkshrc .ml .mli .mm .moji .ms .mx .n .ndjson .nim .nsh .nsi .nu .nvue .pac .pas .patch .php .php3 .php4 .php5 .phtml .pike .pl .pm .pod .pro .profile .proj .prolog .promql .properties .props .proto .ps1 .psd1 .psgi .psi .psl .psm1 .purs .py .pyi .pyw .pyx .qml .r .razor .rb .rc .reg .rej .resources .rest .resx .rex .rhai .roff .rs .rviz .sass .sc .scala .scm .scss .sh .shrc .shtm .shtml .sln .slnx .sol .spk .sqf .sql .sqs .srt .ss .ssa .svelte .swift .syn .t .targets .tcl .thrift .tmac .toml .troff .ts .tsx .txt .uml .user .uts .v .vala .vb .vbproj .vbs .vdproj .vh .vhd .vhdl .volt .vpy .vue .wer .wsdl .wxi .wxl .wxs .x10 .xaml .xc .xfrm .xft .xht .xhtml .xml .xpt .xsd .xshd .xsl .xslt .xtend .yaml .yml .zig .zlogin .zlogout .zprofile .zshrc .rtf".Split(' '),
    };

    internal static IEnumerable<string> FindCandidates(string path)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        // These extensions depend on content or overlap different renderer families.
        if (Path.GetExtension(path).ToLowerInvariant() is ".mdc" or ".bin" or ".appimage" || Directory.Exists(path))
            yield break;
        foreach (KeyValuePair<string, string[]> format in Formats)
            if (format.Value.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
                yield return format.Key;
    }
}
