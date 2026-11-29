using System.Collections.Frozen;
using RavenCommander.Core.Locations;
using RavenCommander.Core.Panels;

namespace RavenCommander.Desktop.ViewModels;

/// <summary>A Nerd Font glyph and its color ("#RRGGBB") for a panel row.</summary>
public readonly record struct FileIcon(string Glyph, string Color);

/// <summary>
/// Picks the icon of a panel row by kind, well-known name and extension. The glyphs are code points of the
/// bundled Symbols Nerd Font (Assets/Fonts); the colors follow the usual file type colors of eza / nvim-web-devicons.
/// </summary>
public static class FileIcons
{
    public static FileIcon Of(PanelItem item)
    {
        if (item.IsParentLink)
            return ParentIcon;
        var entry = item.Entry;
        if (entry.IsBrokenLink)
            return BrokenIcon;
        var name = item.Name.Display;
        if (item.IsDirectoryLike)
            return FolderIcons.TryGetValue(name, out var folder) ? folder : entry.IsSymbolicLink ? FolderLinkIcon : FolderIcon;
        switch (entry.Kind)
        {
            case FileKind.BlockDevice:
                return BlockDeviceIcon;
            case FileKind.CharacterDevice:
                return CharDeviceIcon;
            case FileKind.Fifo:
                return FifoIcon;
            case FileKind.Socket:
                return SocketIcon;
        }
        if (NameIcons.TryGetValue(name, out var named))
            return named;
        if (item.Name.Extension is { Length: > 0 } ext && ExtensionIcons.TryGetValue(ext, out var typed))
            return typed;
        if (entry.IsSymbolicLink)
            return FileLinkIcon;
        return (entry.Mode & 0b001_001_001) != 0 ? ExecutableIcon : PlainFileIcon;
    }

    /// <summary>Every icon the table can give (the tests check that the font has each glyph).</summary>
    internal static IEnumerable<FileIcon> All =>
    [
        ParentIcon, FolderIcon, FolderLinkIcon, PlainFileIcon, FileLinkIcon, BrokenIcon, ExecutableIcon,
        BlockDeviceIcon, CharDeviceIcon, FifoIcon, SocketIcon,
        .. FolderIcons.Values, .. NameIcons.Values, .. ExtensionIcons.Values,
    ];

    private static string G(int codePoint) => char.ConvertFromUtf32(codePoint);

    // ---- generated from the Nerd Fonts v3.5.1 glyph names (glyphnames.json) ----
    private static readonly FileIcon ParentIcon = new(G(0xF0737), "#7AA2F7"); // nf-md-arrow_up_bold
    private static readonly FileIcon FolderIcon = new(G(0xF024B), "#E8B04A"); // nf-md-folder
    private static readonly FileIcon FolderLinkIcon = new(G(0xF19EE), "#E8B04A"); // nf-md-folder_arrow_right
    private static readonly FileIcon PlainFileIcon = new(G(0xF0224), "#8A929E"); // nf-md-file_outline
    private static readonly FileIcon FileLinkIcon = new(G(0xF1177), "#8A929E"); // nf-md-file_link
    private static readonly FileIcon BrokenIcon = new(G(0xF0338), "#D9534F"); // nf-md-link_off
    private static readonly FileIcon ExecutableIcon = new(G(0xF018D), "#89E051"); // nf-md-console
    private static readonly FileIcon BlockDeviceIcon = new(G(0xF02CA), "#A68DA4"); // nf-md-harddisk
    private static readonly FileIcon CharDeviceIcon = new(G(0xF061A), "#A68DA4"); // nf-md-chip
    private static readonly FileIcon FifoIcon = new(G(0xF07E5), "#A68DA4"); // nf-md-pipe
    private static readonly FileIcon SocketIcon = new(G(0xF0427), "#A68DA4"); // nf-md-power_socket

    private static readonly FrozenDictionary<string, FileIcon> FolderIcons = new Dictionary<string, FileIcon>
    {
        [".git"] = new(G(0xE5FB), "#F14E32"), // nf-custom-folder_git
        [".github"] = new(G(0xE5FD), "#E8B04A"), // nf-custom-folder_github
        ["node_modules"] = new(G(0xF0399), "#E8274B"), // nf-md-nodejs
        [".config"] = new(G(0xF107F), "#E8B04A"), // nf-md-folder_cog
        ["config"] = new(G(0xF107F), "#E8B04A"), // nf-md-folder_cog
        ["Desktop"] = new(G(0xF07C0), "#E8B04A"), // nf-md-desktop_classic
        ["Downloads"] = new(G(0xF024D), "#E8B04A"), // nf-md-folder_download
        ["Documents"] = new(G(0xF0C82), "#E8B04A"), // nf-md-folder_text
        ["Pictures"] = new(G(0xF024F), "#E8B04A"), // nf-md-folder_image
        ["Images"] = new(G(0xF024F), "#E8B04A"), // nf-md-folder_image
        ["Photos"] = new(G(0xF024F), "#E8B04A"), // nf-md-folder_image
        ["Music"] = new(G(0xF1359), "#E8B04A"), // nf-md-folder_music
        ["Videos"] = new(G(0xF19FA), "#E8B04A"), // nf-md-folder_play
        ["Public"] = new(G(0xF024C), "#E8B04A"), // nf-md-folder_account
        ["Templates"] = new(G(0xF069D), "#E8B04A"), // nf-md-folder_star
        [".ssh"] = new(G(0xF08AC), "#E8B04A"), // nf-md-folder_key
        [".gnupg"] = new(G(0xF08AC), "#E8B04A"), // nf-md-folder_key
        [".Trash"] = new(G(0xF0A79), "#E8B04A"), // nf-md-trash_can
        ["Trash"] = new(G(0xF0A79), "#E8B04A"), // nf-md-trash_can
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, FileIcon> NameIcons = new Dictionary<string, FileIcon>
    {
        ["makefile"] = new(G(0xE673), "#6D8086"), // nf-seti-makefile
        ["gnumakefile"] = new(G(0xE673), "#6D8086"), // nf-seti-makefile
        ["cmakelists.txt"] = new(G(0xE794), "#6D8086"), // nf-dev-cmake
        ["dockerfile"] = new(G(0xF0868), "#458EE6"), // nf-md-docker
        ["containerfile"] = new(G(0xF0868), "#458EE6"), // nf-md-docker
        ["docker-compose.yml"] = new(G(0xF0868), "#458EE6"), // nf-md-docker
        ["docker-compose.yaml"] = new(G(0xF0868), "#458EE6"), // nf-md-docker
        ["compose.yml"] = new(G(0xF0868), "#458EE6"), // nf-md-docker
        ["compose.yaml"] = new(G(0xF0868), "#458EE6"), // nf-md-docker
        [".dockerignore"] = new(G(0xF0868), "#458EE6"), // nf-md-docker
        ["license"] = new(G(0xF0FC3), "#D0BF41"), // nf-md-license
        ["licence"] = new(G(0xF0FC3), "#D0BF41"), // nf-md-license
        ["copying"] = new(G(0xF0FC3), "#D0BF41"), // nf-md-license
        ["license.md"] = new(G(0xF0FC3), "#D0BF41"), // nf-md-license
        ["license.txt"] = new(G(0xF0FC3), "#D0BF41"), // nf-md-license
        ["licence.md"] = new(G(0xF0FC3), "#D0BF41"), // nf-md-license
        ["copying.md"] = new(G(0xF0FC3), "#D0BF41"), // nf-md-license
        ["readme"] = new(G(0xE66A), "#519ABA"), // nf-seti-info
        ["readme.md"] = new(G(0xE66A), "#519ABA"), // nf-seti-info
        ["readme.txt"] = new(G(0xE66A), "#519ABA"), // nf-seti-info
        ["readme.rst"] = new(G(0xE66A), "#519ABA"), // nf-seti-info
        ["changelog"] = new(G(0xF02DA), "#7EBAE4"), // nf-md-history
        ["changelog.md"] = new(G(0xF02DA), "#7EBAE4"), // nf-md-history
        ["package.json"] = new(G(0xE616), "#E8274B"), // nf-seti-npm
        ["package-lock.json"] = new(G(0xE616), "#E8274B"), // nf-seti-npm
        [".npmrc"] = new(G(0xE616), "#E8274B"), // nf-seti-npm
        ["cargo.toml"] = new(G(0xE68B), "#DEA584"), // nf-seti-rust
        ["cargo.lock"] = new(G(0xE68B), "#DEA584"), // nf-seti-rust
        ["go.mod"] = new(G(0xE627), "#00ADD8"), // nf-seti-go
        ["go.sum"] = new(G(0xE627), "#00ADD8"), // nf-seti-go
        [".gitignore"] = new(G(0xE65D), "#F14E32"), // nf-seti-git
        [".gitattributes"] = new(G(0xE65D), "#F14E32"), // nf-seti-git
        [".gitmodules"] = new(G(0xE65D), "#F14E32"), // nf-seti-git
        [".gitconfig"] = new(G(0xE65D), "#F14E32"), // nf-seti-git
        [".mailmap"] = new(G(0xE65D), "#F14E32"), // nf-seti-git
        [".bashrc"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        [".bash_profile"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        [".bash_logout"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        [".zshrc"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        [".zprofile"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        [".profile"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        [".vimrc"] = new(G(0xE62B), "#019833"), // nf-custom-vim
        [".gvimrc"] = new(G(0xE62B), "#019833"), // nf-custom-vim
        [".editorconfig"] = new(G(0xE652), "#6D8086"), // nf-seti-editorconfig
        ["pkgbuild"] = new(G(0xF03D6), "#0F94D2"), // nf-md-package_variant
        ["global.json"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["directory.build.props"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["directory.build.targets"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["directory.packages.props"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["nuget.config"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["flake.nix"] = new(G(0xF1105), "#7EBAE4"), // nf-md-nix
        ["flake.lock"] = new(G(0xF1105), "#7EBAE4"), // nf-md-nix
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, FileIcon> ExtensionIcons = new Dictionary<string, FileIcon>
    {
        ["cs"] = new(G(0xE648), "#9B4F96"), // nf-seti-c_sharp
        ["csx"] = new(G(0xE648), "#9B4F96"), // nf-seti-c_sharp
        ["fs"] = new(G(0xE65A), "#378BBA"), // nf-seti-f_sharp
        ["fsi"] = new(G(0xE65A), "#378BBA"), // nf-seti-f_sharp
        ["fsx"] = new(G(0xE65A), "#378BBA"), // nf-seti-f_sharp
        ["csproj"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["fsproj"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["vbproj"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["sln"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["slnx"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["props"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["targets"] = new(G(0xE77F), "#854CC7"), // nf-dev-dotnet
        ["c"] = new(G(0xE649), "#599EFF"), // nf-seti-c
        ["h"] = new(G(0xF0671), "#A074C4"), // nf-md-language_c
        ["cpp"] = new(G(0xE646), "#F34B7D"), // nf-seti-cpp
        ["cc"] = new(G(0xE646), "#F34B7D"), // nf-seti-cpp
        ["cxx"] = new(G(0xE646), "#F34B7D"), // nf-seti-cpp
        ["c++"] = new(G(0xE646), "#F34B7D"), // nf-seti-cpp
        ["hpp"] = new(G(0xE646), "#F34B7D"), // nf-seti-cpp
        ["hh"] = new(G(0xE646), "#F34B7D"), // nf-seti-cpp
        ["hxx"] = new(G(0xE646), "#F34B7D"), // nf-seti-cpp
        ["rs"] = new(G(0xE68B), "#DEA584"), // nf-seti-rust
        ["go"] = new(G(0xE627), "#00ADD8"), // nf-seti-go
        ["py"] = new(G(0xE606), "#FFBC03"), // nf-seti-python
        ["pyw"] = new(G(0xE606), "#FFBC03"), // nf-seti-python
        ["pyi"] = new(G(0xE606), "#FFBC03"), // nf-seti-python
        ["ipynb"] = new(G(0xE80F), "#F57D01"), // nf-dev-jupyter
        ["js"] = new(G(0xE60C), "#CBCB41"), // nf-seti-javascript
        ["mjs"] = new(G(0xE60C), "#CBCB41"), // nf-seti-javascript
        ["cjs"] = new(G(0xE60C), "#CBCB41"), // nf-seti-javascript
        ["jsx"] = new(G(0xE625), "#20C2E3"), // nf-seti-react
        ["tsx"] = new(G(0xE625), "#20C2E3"), // nf-seti-react
        ["ts"] = new(G(0xE628), "#519ABA"), // nf-seti-typescript
        ["mts"] = new(G(0xE628), "#519ABA"), // nf-seti-typescript
        ["cts"] = new(G(0xE628), "#519ABA"), // nf-seti-typescript
        ["java"] = new(G(0xE66D), "#CC3E44"), // nf-seti-java
        ["jar"] = new(G(0xE66D), "#CC3E44"), // nf-seti-java
        ["class"] = new(G(0xE66D), "#CC3E44"), // nf-seti-java
        ["kt"] = new(G(0xE634), "#7F52FF"), // nf-seti-kotlin
        ["kts"] = new(G(0xE634), "#7F52FF"), // nf-seti-kotlin
        ["scala"] = new(G(0xE68E), "#CC3E44"), // nf-seti-scala
        ["sc"] = new(G(0xE68E), "#CC3E44"), // nf-seti-scala
        ["clj"] = new(G(0xE642), "#8DC149"), // nf-seti-clojure
        ["cljs"] = new(G(0xE642), "#8DC149"), // nf-seti-clojure
        ["cljc"] = new(G(0xE642), "#8DC149"), // nf-seti-clojure
        ["edn"] = new(G(0xE642), "#8DC149"), // nf-seti-clojure
        ["rb"] = new(G(0xE605), "#CC342D"), // nf-seti-ruby
        ["gemspec"] = new(G(0xE605), "#CC342D"), // nf-seti-ruby
        ["php"] = new(G(0xE608), "#A074C4"), // nf-seti-php
        ["lua"] = new(G(0xE620), "#51A0CF"), // nf-seti-lua
        ["pl"] = new(G(0xE67E), "#519ABA"), // nf-seti-perl
        ["pm"] = new(G(0xE67E), "#519ABA"), // nf-seti-perl
        ["r"] = new(G(0xE68A), "#2266BA"), // nf-seti-r
        ["rmd"] = new(G(0xE68A), "#2266BA"), // nf-seti-r
        ["jl"] = new(G(0xE624), "#A270BA"), // nf-seti-julia
        ["zig"] = new(G(0xE6A9), "#F69A1B"), // nf-seti-zig
        ["nim"] = new(G(0xE677), "#F3D400"), // nf-seti-nim
        ["swift"] = new(G(0xE699), "#E37933"), // nf-seti-swift
        ["dart"] = new(G(0xE64C), "#03589C"), // nf-seti-dart
        ["ex"] = new(G(0xE62D), "#A074C4"), // nf-seti-elixir
        ["exs"] = new(G(0xE62D), "#A074C4"), // nf-seti-elixir
        ["heex"] = new(G(0xE62D), "#A074C4"), // nf-seti-elixir
        ["hs"] = new(G(0xE61F), "#A074C4"), // nf-seti-haskell
        ["lhs"] = new(G(0xE61F), "#A074C4"), // nf-seti-haskell
        ["ml"] = new(G(0xE67A), "#E37933"), // nf-seti-ocaml
        ["mli"] = new(G(0xE67A), "#E37933"), // nf-seti-ocaml
        ["elm"] = new(G(0xE62C), "#519ABA"), // nf-seti-elm
        ["vala"] = new(G(0xE69E), "#7239B3"), // nf-seti-vala
        ["d"] = new(G(0xE651), "#B03931"), // nf-seti-d
        ["asm"] = new(G(0xE637), "#0091BD"), // nf-seti-asm
        ["s"] = new(G(0xE637), "#0091BD"), // nf-seti-asm
        ["wasm"] = new(G(0xE6A1), "#5C4CDB"), // nf-seti-wasm
        ["wat"] = new(G(0xE6A1), "#5C4CDB"), // nf-seti-wasm
        ["vue"] = new(G(0xE6A0), "#8DC149"), // nf-seti-vue
        ["svelte"] = new(G(0xE697), "#FF3E00"), // nf-seti-svelte
        ["sh"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        ["bash"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        ["zsh"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        ["fish"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        ["ksh"] = new(G(0xE691), "#89E051"), // nf-seti-shell
        ["ps1"] = new(G(0xE683), "#4273CA"), // nf-seti-powershell
        ["psm1"] = new(G(0xE683), "#4273CA"), // nf-seti-powershell
        ["psd1"] = new(G(0xE683), "#4273CA"), // nf-seti-powershell
        ["bat"] = new(G(0xF018D), "#C1F12E"), // nf-md-console
        ["cmd"] = new(G(0xF018D), "#C1F12E"), // nf-md-console
        ["html"] = new(G(0xE60E), "#E44D26"), // nf-seti-html
        ["htm"] = new(G(0xE60E), "#E44D26"), // nf-seti-html
        ["xhtml"] = new(G(0xE60E), "#E44D26"), // nf-seti-html
        ["css"] = new(G(0xE614), "#42A5F5"), // nf-seti-css
        ["scss"] = new(G(0xE603), "#F55385"), // nf-seti-sass
        ["sass"] = new(G(0xE603), "#F55385"), // nf-seti-sass
        ["less"] = new(G(0xE60B), "#7E57C2"), // nf-seti-less
        ["json"] = new(G(0xE60B), "#CBCB41"), // nf-seti-json
        ["jsonc"] = new(G(0xE60B), "#CBCB41"), // nf-seti-json
        ["json5"] = new(G(0xE60B), "#CBCB41"), // nf-seti-json
        ["xml"] = new(G(0xE619), "#E37933"), // nf-seti-xml
        ["xaml"] = new(G(0xE619), "#E37933"), // nf-seti-xml
        ["axaml"] = new(G(0xE619), "#E37933"), // nf-seti-xml
        ["xsd"] = new(G(0xE619), "#E37933"), // nf-seti-xml
        ["xsl"] = new(G(0xE619), "#E37933"), // nf-seti-xml
        ["xslt"] = new(G(0xE619), "#E37933"), // nf-seti-xml
        ["plist"] = new(G(0xE619), "#E37933"), // nf-seti-xml
        ["yml"] = new(G(0xE6A8), "#6D8086"), // nf-seti-yml
        ["yaml"] = new(G(0xE6A8), "#6D8086"), // nf-seti-yml
        ["toml"] = new(G(0xE615), "#6D8086"), // nf-seti-config
        ["ini"] = new(G(0xE615), "#6D8086"), // nf-seti-config
        ["conf"] = new(G(0xE615), "#6D8086"), // nf-seti-config
        ["cfg"] = new(G(0xE615), "#6D8086"), // nf-seti-config
        ["env"] = new(G(0xE615), "#6D8086"), // nf-seti-config
        ["properties"] = new(G(0xE615), "#6D8086"), // nf-seti-config
        ["nix"] = new(G(0xF1105), "#7EBAE4"), // nf-md-nix
        ["tf"] = new(G(0xE69A), "#5F43E9"), // nf-seti-terraform
        ["tfvars"] = new(G(0xE69A), "#5F43E9"), // nf-seti-terraform
        ["graphql"] = new(G(0xE662), "#E535AB"), // nf-seti-graphql
        ["gql"] = new(G(0xE662), "#E535AB"), // nf-seti-graphql
        ["vim"] = new(G(0xE62B), "#019833"), // nf-custom-vim
        ["gradle"] = new(G(0xE660), "#005F87"), // nf-seti-gradle
        ["md"] = new(G(0xE609), "#6D8086"), // nf-seti-markdown
        ["markdown"] = new(G(0xE609), "#6D8086"), // nf-seti-markdown
        ["mdx"] = new(G(0xE609), "#6D8086"), // nf-seti-markdown
        ["txt"] = new(G(0xF09EE), "#89E051"), // nf-md-file_document_outline
        ["rst"] = new(G(0xF09EE), "#89E051"), // nf-md-file_document_outline
        ["log"] = new(G(0xF1085), "#6D8086"), // nf-md-math_log
        ["pdf"] = new(G(0xE67D), "#B30B00"), // nf-seti-pdf
        ["doc"] = new(G(0xF022C), "#185ABD"), // nf-md-file_word
        ["docx"] = new(G(0xF022C), "#185ABD"), // nf-md-file_word
        ["odt"] = new(G(0xF022C), "#185ABD"), // nf-md-file_word
        ["rtf"] = new(G(0xF022C), "#185ABD"), // nf-md-file_word
        ["xls"] = new(G(0xF021B), "#207245"), // nf-md-file_excel
        ["xlsx"] = new(G(0xF021B), "#207245"), // nf-md-file_excel
        ["ods"] = new(G(0xF021B), "#207245"), // nf-md-file_excel
        ["csv"] = new(G(0xE64A), "#89E051"), // nf-seti-csv
        ["tsv"] = new(G(0xE64A), "#89E051"), // nf-seti-csv
        ["ppt"] = new(G(0xF0227), "#CB4A32"), // nf-md-file_powerpoint
        ["pptx"] = new(G(0xF0227), "#CB4A32"), // nf-md-file_powerpoint
        ["odp"] = new(G(0xF0227), "#CB4A32"), // nf-md-file_powerpoint
        ["tex"] = new(G(0xE69B), "#3D6117"), // nf-seti-tex
        ["bib"] = new(G(0xE69B), "#3D6117"), // nf-seti-tex
        ["sty"] = new(G(0xE69B), "#3D6117"), // nf-seti-tex
        ["cls"] = new(G(0xE69B), "#3D6117"), // nf-seti-tex
        ["epub"] = new(G(0xF00BD), "#D6A86A"), // nf-md-book_open
        ["mobi"] = new(G(0xF00BD), "#D6A86A"), // nf-md-book_open
        ["djvu"] = new(G(0xF00BD), "#D6A86A"), // nf-md-book_open
        ["png"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["jpg"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["jpeg"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["gif"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["bmp"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["webp"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["tif"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["tiff"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["ico"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["heic"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["heif"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["avif"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["jxl"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["raw"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["cr2"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["nef"] = new(G(0xF021F), "#A074C4"), // nf-md-file_image
        ["svg"] = new(G(0xE698), "#FFB13B"), // nf-seti-svg
        ["psd"] = new(G(0xE67F), "#31A8FF"), // nf-seti-photoshop
        ["ai"] = new(G(0xE669), "#FF9A00"), // nf-seti-illustrator
        ["blend"] = new(G(0xF0CEB), "#EA7600"), // nf-md-blender
        ["mp3"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["flac"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["ogg"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["oga"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["opus"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["wav"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["m4a"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["aac"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["wma"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["aiff"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["mid"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["midi"] = new(G(0xF0223), "#D39EDE"), // nf-md-file_music
        ["mp4"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["mkv"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["avi"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["mov"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["webm"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["wmv"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["m4v"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["flv"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["mpg"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["mpeg"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["ogv"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["3gp"] = new(G(0xF022B), "#FD971F"), // nf-md-file_video
        ["srt"] = new(G(0xF0A16), "#FFB13B"), // nf-md-subtitles
        ["vtt"] = new(G(0xF0A16), "#FFB13B"), // nf-md-subtitles
        ["ass"] = new(G(0xF0A16), "#FFB13B"), // nf-md-subtitles
        ["ssa"] = new(G(0xF0A16), "#FFB13B"), // nf-md-subtitles
        ["sub"] = new(G(0xF0A16), "#FFB13B"), // nf-md-subtitles
        ["zip"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["7z"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["rar"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["tar"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["gz"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["tgz"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["bz2"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["tbz2"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["xz"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["txz"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["zst"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["lz"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["lzma"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["lz4"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["cab"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["cpio"] = new(G(0xF05C4), "#ECA517"), // nf-md-zip_box
        ["iso"] = new(G(0xF05EE), "#A68DA4"), // nf-md-disc
        ["img"] = new(G(0xF05EE), "#A68DA4"), // nf-md-disc
        ["dmg"] = new(G(0xF05EE), "#A68DA4"), // nf-md-disc
        ["qcow2"] = new(G(0xF05EE), "#A68DA4"), // nf-md-disc
        ["vdi"] = new(G(0xF05EE), "#A68DA4"), // nf-md-disc
        ["vmdk"] = new(G(0xF05EE), "#A68DA4"), // nf-md-disc
        ["deb"] = new(G(0xF08DA), "#A80030"), // nf-md-debian
        ["rpm"] = new(G(0xF316), "#EE0000"), // nf-linux-redhat
        ["appimage"] = new(G(0xF03D6), "#0F94D2"), // nf-md-package_variant
        ["flatpak"] = new(G(0xF03D6), "#0F94D2"), // nf-md-package_variant
        ["flatpakref"] = new(G(0xF03D6), "#0F94D2"), // nf-md-package_variant
        ["snap"] = new(G(0xF03D6), "#0F94D2"), // nf-md-package_variant
        ["apk"] = new(G(0xF0032), "#34A853"), // nf-md-android
        ["aab"] = new(G(0xF0032), "#34A853"), // nf-md-android
        ["exe"] = new(G(0xF08C6), "#9F0500"), // nf-md-application
        ["msi"] = new(G(0xF08C6), "#9F0500"), // nf-md-application
        ["dll"] = new(G(0xF107B), "#8A929E"), // nf-md-file_cog
        ["so"] = new(G(0xF107B), "#8A929E"), // nf-md-file_cog
        ["dylib"] = new(G(0xF107B), "#8A929E"), // nf-md-file_cog
        ["a"] = new(G(0xF107B), "#8A929E"), // nf-md-file_cog
        ["o"] = new(G(0xF107B), "#8A929E"), // nf-md-file_cog
        ["ko"] = new(G(0xF107B), "#8A929E"), // nf-md-file_cog
        ["lib"] = new(G(0xF107B), "#8A929E"), // nf-md-file_cog
        ["ttf"] = new(G(0xF06D6), "#8A929E"), // nf-md-format_font
        ["otf"] = new(G(0xF06D6), "#8A929E"), // nf-md-format_font
        ["woff"] = new(G(0xF06D6), "#8A929E"), // nf-md-format_font
        ["woff2"] = new(G(0xF06D6), "#8A929E"), // nf-md-format_font
        ["eot"] = new(G(0xF06D6), "#8A929E"), // nf-md-format_font
        ["fon"] = new(G(0xF06D6), "#8A929E"), // nf-md-format_font
        ["db"] = new(G(0xE64D), "#8A929E"), // nf-seti-db
        ["sqlite"] = new(G(0xE64D), "#8A929E"), // nf-seti-db
        ["sqlite3"] = new(G(0xE64D), "#8A929E"), // nf-seti-db
        ["db3"] = new(G(0xE64D), "#8A929E"), // nf-seti-db
        ["sql"] = new(G(0xF01BC), "#8A929E"), // nf-md-database
        ["lock"] = new(G(0xE672), "#8A929E"), // nf-seti-lock
        ["key"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["pem"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["crt"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["cer"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["der"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["p12"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["pfx"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["asc"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["gpg"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["sig"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["pub"] = new(G(0xF0306), "#E8B04A"), // nf-md-key
        ["desktop"] = new(G(0xF08C6), "#7E57C2"), // nf-md-application
        ["service"] = new(G(0xF0493), "#6D8086"), // nf-md-cog
        ["timer"] = new(G(0xF0493), "#6D8086"), // nf-md-cog
        ["socket"] = new(G(0xF0493), "#6D8086"), // nf-md-cog
        ["mount"] = new(G(0xF0493), "#6D8086"), // nf-md-cog
        ["target"] = new(G(0xF0493), "#6D8086"), // nf-md-cog
        ["diff"] = new(G(0xF08AA), "#6D8086"), // nf-md-file_compare
        ["patch"] = new(G(0xF08AA), "#6D8086"), // nf-md-file_compare
        ["ics"] = new(G(0xF00ED), "#2B9EF3"), // nf-md-calendar
        ["vcf"] = new(G(0xF00ED), "#2B9EF3"), // nf-md-calendar
        ["eml"] = new(G(0xF01F0), "#2B9EF3"), // nf-md-email_outline
        ["msg"] = new(G(0xF01F0), "#2B9EF3"), // nf-md-email_outline
        ["mbox"] = new(G(0xF01F0), "#2B9EF3"), // nf-md-email_outline
        ["url"] = new(G(0xF059F), "#2B9EF3"), // nf-md-web
        ["webloc"] = new(G(0xF059F), "#2B9EF3"), // nf-md-web
        ["torrent"] = new(G(0xF0347), "#CC3E44"), // nf-md-magnet
        ["bak"] = new(G(0xF006F), "#6D8086"), // nf-md-backup_restore
        ["old"] = new(G(0xF006F), "#6D8086"), // nf-md-backup_restore
        ["orig"] = new(G(0xF006F), "#6D8086"), // nf-md-backup_restore
        ["swp"] = new(G(0xF006F), "#6D8086"), // nf-md-backup_restore
        ["tmp"] = new(G(0xF006F), "#6D8086"), // nf-md-backup_restore
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
}
