param(
    [ValidateSet('Both','VisualStudio','VSCode')] [string]$Editor = 'Both',
    [switch]$Install
)
$ErrorActionPreference = 'Stop'
$assets = Join-Path $PSScriptRoot '../CODE.Framework.Services.Dsl/Editor'
$out = Join-Path $PSScriptRoot 'bin'
$stage = Join-Path $PSScriptRoot "obj/$([guid]::NewGuid())"
$server = Join-Path $stage 'publish'
$version = ([xml](Get-Content "$PSScriptRoot/VisualStudio/extension.vsixmanifest" -Raw)).PackageManifest.Metadata.Identity.Version
dotnet publish "$PSScriptRoot/LanguageServer" -c Release -o $server -p:NuGetAudit=false
if ($LASTEXITCODE) { throw 'Server publish failed.' }
$notices = Join-Path $server 'Notices'
[void][IO.Directory]::CreateDirectory($notices)
Copy-Item "$PSScriptRoot/../LICENSE" "$notices/CODE.Framework.txt"
Copy-Item "$assets/../licenses/Markdig.txt" $notices
$restore = Get-Content "$PSScriptRoot/LanguageServer/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
foreach ($library in $restore.libraries.Keys | Where-Object { $_ -match '^Microsoft.CodeAnalysis.(Common|CSharp)/' }) {
    foreach ($folder in $restore.packageFolders.Keys) {
        $notice = Join-Path $folder $restore.libraries[$library].path 'ThirdPartyNotices.rtf'
        if (Test-Path $notice) {
            Copy-Item $notice "$notices/$($library.Split('/')[0]).rtf"
            break
        }
    }
}
[void][IO.Directory]::CreateDirectory($out)
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Save-ExtensionPackage($Root, $Name) {
    $types = '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
    foreach ($ext in (Get-ChildItem $Root -File -Recurse | ForEach-Object { $_.Extension.TrimStart('.') } | Sort-Object -Unique)) {
        $mime = switch ($ext) {
            'vsixmanifest' { 'text/xml' }
            'json' { 'application/json' }
            'svg' { 'image/svg+xml' }
            'js' { 'application/javascript' }
            default { 'application/octet-stream' }
        }
        $types += "<Default Extension=""$ext"" ContentType=""$mime""/>"
    }
    [IO.File]::WriteAllText("$Root/[Content_Types].xml", "$types</Types>")
    $package = "$out/$Name.vsix"
    [IO.Compression.ZipFile]::CreateFromDirectory($Root, "$stage/$Name.vsix")
    Copy-Item -LiteralPath "$stage/$Name.vsix" -Destination $package -Force
    $release = Join-Path $out $version
    [void][IO.Directory]::CreateDirectory($release)
    Copy-Item -LiteralPath $package -Destination "$release/$Name.vsix" -Force
    Write-Host "$package ($((Get-Item $package).Length) bytes)"
}

if ($Editor -ne 'VisualStudio') {
    $root = "$stage/code"
    $ext = "$root/extension"
    [void][IO.Directory]::CreateDirectory("$ext/Syntaxes")
    Copy-Item "$server" "$ext/Server" -Recurse
    Copy-Item "$assets/Syntaxes/*.json" "$ext/Syntaxes"
    Copy-Item "$assets/*.json","$PSScriptRoot/VSCode/*" $ext
    $manifest = Get-Content "$assets/package.json" -Raw | ConvertFrom-Json
    $manifest.version = $version
    $manifest.description = 'Edit CODE Framework service contracts with live diagnostics, completion, navigation and previews.'
    $manifest | Add-Member capabilities @{untrustedWorkspaces=@{supported='limited';description='Only open files are analyzed in restricted mode.'}}
    $manifest | Add-Member main './extension.js'
    $manifest.contributes.languages[0] | Add-Member icon @{ light='./contract.svg'; dark='./contract.svg' }
    $manifest | Add-Member activationEvents @('workspaceContains:**/*.codecontract','onLanguage:codecontract')
    $manifest.contributes | Add-Member commands @(
        @{command='codecontract.restart';title='Restart Contract Server'}
        @{command='codecontract.definition';title='Go to Contract Definition'}
        @{command='codecontract.generated';title='Preview Generated Contract C#'}
        @{command='codecontract.routes';title='Preview Contract REST Operations'}
        @{command='codecontract.scaffold';title='Insert Contract Scaffold'}
    )
    $manifest.contributes | Add-Member configuration @{title='CODE Framework Contracts'; properties=@{
        'codecontract.codeLens'=@{type='boolean';default=$false;description='Show REST methods and async behavior above operations.'}
    }}
    $manifest | ConvertTo-Json -Depth 15 | Set-Content "$ext/package.json" -Encoding utf8
    @"
<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">
  <Metadata>
    <Identity Id="$($manifest.name)" Version="$($manifest.version)" Language="en-US" Publisher="$($manifest.publisher)" />
    <DisplayName>$($manifest.displayName)</DisplayName>
    <Description>Language support for CODE Framework service contracts.</Description>
    <Properties><Property Id="Microsoft.VisualStudio.Code.Engine" Value="$($manifest.engines.vscode)" /></Properties>
  </Metadata>
  <Installation><InstallationTarget Id="Microsoft.VisualStudio.Code" /></Installation>
  <Assets><Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true" /></Assets>
</PackageManifest>
"@ | Set-Content "$root/extension.vsixmanifest" -Encoding utf8
    Save-ExtensionPackage $root 'CodeContract.VSCode'
    if ($Install) {
        code --install-extension "$out/CodeContract.VSCode.vsix" --force
        if ($LASTEXITCODE) { throw 'VS Code install failed.' }
    }
}

if ($Editor -ne 'VSCode') {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
    $vs = & $vswhere -latest -property installationPath
    if (!$vs) { throw 'Visual Studio installation required to build the Visual Studio VSIX.' }
    $root = "$stage/vs"
    dotnet build "$PSScriptRoot/VisualStudio" -c Release -p:BuildVsix=true -p:BaseIntermediateOutputPath=obj/vsix/ "-p:IdePath=$vs\Common7\IDE" -p:NuGetAudit=false
    if ($LASTEXITCODE) { throw 'Visual Studio client build failed.' }
    [void][IO.Directory]::CreateDirectory($root)
    Copy-Item "$PSScriptRoot/VisualStudio/bin/Release/net48/CODE.Framework.Services.Dsl.VisualStudio.dll","$PSScriptRoot/VisualStudio/extension.vsixmanifest","$PSScriptRoot/VisualStudio/Contract.pkgdef" $root
    Copy-Item $server "$root/Server" -Recurse
    & "$assets/Install-CodeContractHighlighting.ps1" -Editor VisualStudio -BundleDirectory "$root/Grammars/CodeContract"
    Save-ExtensionPackage $root 'CodeContract.VisualStudio'
    if ($Install) { & "$vs/Common7/IDE/VSIXInstaller.exe" "$out/CodeContract.VisualStudio.vsix" }
}
