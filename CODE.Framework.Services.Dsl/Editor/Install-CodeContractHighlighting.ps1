param(
    [ValidateSet('Both', 'VisualStudio', 'VSCode')]
    [string]$Editor = 'Both',
    [string]$BundleDirectory
)

$profileDirectory = [Environment]::GetFolderPath('UserProfile')
$grammarFile = 'codecontract.tmLanguage.json'
$grammarSource = Join-Path (Join-Path $PSScriptRoot 'Syntaxes') $grammarFile
$snippetFile = 'codecontract.snippets.json'

if ($Editor -in 'Both', 'VisualStudio') {
    $visualStudioBundle = Join-Path $profileDirectory '.vs/Extensions/CodeContract'
    if ($BundleDirectory) { $visualStudioBundle = $BundleDirectory }
    $visualStudioSyntaxes = Join-Path $visualStudioBundle 'Syntaxes'
    [void][IO.Directory]::CreateDirectory($visualStudioSyntaxes)
    Copy-Item -LiteralPath $grammarSource -Destination (Join-Path $visualStudioSyntaxes $grammarFile) -Force -ErrorAction Stop
    $themeFile = [IO.Path]::ChangeExtension($grammarFile, '.tmtheme')
    $themeSource = Join-Path (Split-Path $grammarSource) $themeFile
    Copy-Item -LiteralPath $themeSource -Destination (Join-Path $visualStudioSyntaxes $themeFile) -Force -ErrorAction Stop

    $visualStudioSnippets = Join-Path $visualStudioBundle 'Snippets'
    [void][IO.Directory]::CreateDirectory($visualStudioSnippets)
    $snippetCatalog = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot $snippetFile) -ErrorAction Stop | ConvertFrom-Json
    $sha256 = [Security.Cryptography.SHA256]::Create()
    try {
        foreach ($entry in $snippetCatalog.PSObject.Properties) {
            $snippet = $entry.Value
            $prefix = [Security.SecurityElement]::Escape($snippet.prefix)
            $name = [Security.SecurityElement]::Escape($entry.Name)
            $content = [Security.SecurityElement]::Escape(($snippet.body -join "`n"))
            $idBytes = $sha256.ComputeHash([Text.Encoding]::UTF8.GetBytes("source.codecontract:$prefix"))
            $uuid = [Guid]::new([byte[]]$idBytes[0..15])
            $plist = @"
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>name</key><string>$name</string>
  <key>scope</key><string>source.codecontract</string>
  <key>tabTrigger</key><string>$prefix</string>
  <key>content</key><string>$content</string>
  <key>uuid</key><string>$uuid</string>
</dict>
</plist>
"@
            [IO.File]::WriteAllText((Join-Path $visualStudioSnippets ($snippet.prefix + '.tmSnippet')), $plist)
        }
    }
    finally {
        $sha256.Dispose()
    }

    Write-Output "Installed Visual Studio highlighting and completion snippets in $visualStudioBundle"
}

if ($Editor -in 'Both', 'VSCode') {
    $code = Get-Command code -CommandType Application -ErrorAction Stop | Select-Object -First 1
    $manifestSource = Join-Path $PSScriptRoot 'package.json'
    $manifest = Get-Content -Raw -LiteralPath $manifestSource -ErrorAction Stop | ConvertFrom-Json
    $contentTypes = @'
<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="json" ContentType="application/json" />
  <Default Extension="vsixmanifest" ContentType="text/xml" />
</Types>
'@
    $vsixManifest = @"
<?xml version="1.0" encoding="utf-8"?>
<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">
  <Metadata>
    <Identity Id="$($manifest.name)" Version="$($manifest.version)" Language="en-US" Publisher="$($manifest.publisher)" />
    <DisplayName>$([Security.SecurityElement]::Escape($manifest.displayName))</DisplayName>
    <Description>$([Security.SecurityElement]::Escape($manifest.description))</Description>
    <Properties>
      <Property Id="Microsoft.VisualStudio.Code.Engine" Value="$($manifest.engines.vscode)" />
    </Properties>
  </Metadata>
  <Installation>
    <InstallationTarget Id="Microsoft.VisualStudio.Code" />
  </Installation>
  <Assets>
    <Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true" />
  </Assets>
</PackageManifest>
"@

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $vsixPath = Join-Path ([IO.Path]::GetTempPath()) "codecontract-$([Guid]::NewGuid()).vsix"
    try {
        $archive = [IO.Compression.ZipFile]::Open($vsixPath, [IO.Compression.ZipArchiveMode]::Create)
        try {
            $packageEntries = @{
                '[Content_Types].xml' = $contentTypes
                'extension.vsixmanifest' = $vsixManifest
            }
            foreach ($entry in $packageEntries.GetEnumerator()) {
                $writer = [IO.StreamWriter]::new($archive.CreateEntry($entry.Key).Open())
                try {
                    $writer.Write($entry.Value)
                }
                finally {
                    $writer.Dispose()
                }
            }

            $extensionFiles = @('package.json', 'language-configuration.json', "Syntaxes/$grammarFile", $snippetFile)
            foreach ($file in $extensionFiles) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $PSScriptRoot $file), "extension/$file")
            }
        }
        finally {
            $archive.Dispose()
        }

        & $code.Source --install-extension $vsixPath --force
        if (-not $? -or $LASTEXITCODE -ne 0) { throw 'VS Code could not install the CODE Contract highlighting extension.' }
    }
    finally {
        [IO.File]::Delete($vsixPath)
    }
}
