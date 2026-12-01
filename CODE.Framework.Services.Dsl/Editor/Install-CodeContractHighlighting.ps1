param(
    [ValidateSet('Both', 'VisualStudio', 'VSCode')]
    [string]$Editor = 'Both'
)

$profileDirectory = [Environment]::GetFolderPath('UserProfile')
$grammarFile = 'codecontract.tmLanguage.json'
$grammarSource = Join-Path (Join-Path $PSScriptRoot 'Syntaxes') $grammarFile

if ($Editor -in 'Both', 'VisualStudio') {
    $visualStudioSyntaxes = Join-Path $profileDirectory '.vs/Extensions/CodeContract/Syntaxes'
    [void][IO.Directory]::CreateDirectory($visualStudioSyntaxes)
    Copy-Item -LiteralPath $grammarSource -Destination (Join-Path $visualStudioSyntaxes $grammarFile) -Force -ErrorAction Stop
    $themeFile = [IO.Path]::ChangeExtension($grammarFile, '.tmtheme')
    $themeSource = Join-Path (Split-Path $grammarSource) $themeFile
    Copy-Item -LiteralPath $themeSource -Destination (Join-Path $visualStudioSyntaxes $themeFile) -Force -ErrorAction Stop
    Write-Output "Installed Visual Studio highlighting in $visualStudioSyntaxes"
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

            $extensionFiles = @('package.json', 'language-configuration.json', "Syntaxes/$grammarFile")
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
