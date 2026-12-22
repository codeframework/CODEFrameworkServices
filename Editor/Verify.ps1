param([switch]$SkipBuild, [switch]$VSCodeHost, [version]$UpgradeFrom)
$ErrorActionPreference = 'Stop'
if ($UpgradeFrom -and !$VSCodeHost) { throw 'Use -UpgradeFrom with -VSCodeHost.' }
if (!$SkipBuild) { & "$PSScriptRoot/Package.ps1" }
$version = ([xml](Get-Content "$PSScriptRoot/VisualStudio/extension.vsixmanifest" -Raw)).PackageManifest.Metadata.Identity.Version
$artifacts = foreach ($target in 'VSCode','VisualStudio') {
    $path = "$PSScriptRoot/bin/CodeContract.$target.vsix"
    $zip = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        $prefix = if ($target -eq 'VSCode') { 'extension/' } else { '' }
        $required = @('extension.vsixmanifest','[Content_Types].xml')
        $required += 'Markdig.txt','CODE.Framework.txt','Microsoft.CodeAnalysis.CSharp.rtf','Microsoft.CodeAnalysis.Common.rtf' |
            ForEach-Object { $prefix + 'Server/Notices/' + $_ }
        $required += 'CODE.Framework.Services.Dsl.LanguageServer.dll','CODE.Framework.Services.Dsl.LanguageServer.runtimeconfig.json','Microsoft.CodeAnalysis.CSharp.dll','Microsoft.CodeAnalysis.dll','Markdig.dll' |
            ForEach-Object { $prefix + 'Server/' + $_ }
        if ($target -eq 'VSCode') {
            $required += 'extension/extension.js','extension/rpc.js','extension/preview.js','extension/rename.js','extension/package.json','extension/Syntaxes/codecontract.tmLanguage.json'
        } else {
            $required += 'CODE.Framework.Services.Dsl.VisualStudio.dll','Contract.pkgdef','Grammars/CodeContract/Syntaxes/codecontract.tmLanguage.json','Grammars/CodeContract/Snippets/crud.tmSnippet'
        }
        foreach ($file in $required) {
            if (!$zip.GetEntry($file).Length) { throw "Missing or empty $file in $path" }
        }
        $reader = [IO.StreamReader]::new($zip.GetEntry('extension.vsixmanifest').Open())
        try { $manifest = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
        $identity = $manifest.PackageManifest.Metadata.Identity
        if ($identity.Version -ne $version) { throw 'Version mismatch.' }
        if ($target -eq 'VSCode') {
            $reader = [IO.StreamReader]::new($zip.GetEntry('extension/package.json').Open())
            try { $metadata = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            if ("$($metadata.publisher).$($metadata.name)" -cne 'code-framework.codecontract' -or $metadata.version -ne $version -or
                $metadata.name -cne $identity.Id -or $metadata.publisher -cne $identity.Publisher) { throw 'VS Code identity mismatch.' }
        } elseif ($identity.Id -cne 'CODE.Framework.Services.Dsl.VisualStudio' -or $identity.Publisher -cne 'CODE Framework') {
            throw 'Visual Studio identity mismatch.'
        }
        if ((Get-FileHash "$PSScriptRoot/bin/$version/CodeContract.$target.vsix").Hash -ne (Get-FileHash $path).Hash) {
            throw "Versioned $target archive differs from the tested copy."
        }
        $bytes = ($zip.Entries | Measure-Object Length -Sum).Sum
        if ($bytes -gt 16MB -or (Get-Item $path).Length -gt 6MB) { throw 'Review package size before releasing.' }
        [pscustomobject]@{Target=$target;Version=$version;Archive=(Get-Item $path).Length;Expanded=$bytes;SHA256=(Get-FileHash $path).Hash}
    } finally { $zip.Dispose() }
}
$artifacts
powershell.exe -NoProfile -File "$PSScriptRoot/Tests/VisualStudio.ps1"
if ($LASTEXITCODE) { throw 'Visual Studio adapter checks failed.' }
node --test "$PSScriptRoot/Tests/protocol.cjs" "$PSScriptRoot/Tests/complex.cjs"
if ($LASTEXITCODE) { throw 'Protocol checks failed.' }
node "$PSScriptRoot/Tests/performance.cjs"
if ($LASTEXITCODE) { throw 'Performance checks failed.' }
if ($VSCodeHost) {
    $project = "$PSScriptRoot/../Sample.Contracts/Sample.Contracts.csproj"
    dotnet build $project -p:NuGetAudit=false -v:q -clp:ErrorsOnly
    if ($LASTEXITCODE) { throw 'Sample CLI baseline build failed.' }
    $sandbox = Join-Path $PSScriptRoot "obj/host-$([Guid]::NewGuid())"
    $profile = "$sandbox/profile"
    $extensions = "$sandbox/extensions"
    $vsix = "$PSScriptRoot/bin/CodeContract.VSCode.vsix"
    $settings = "$profile/User/settings.json"
    [void][IO.Directory]::CreateDirectory("$profile/User")
    Set-Content -LiteralPath $settings -Value '{"codecontract.codeLens":true,"editor.tabSize":3}' -Encoding utf8
    $originalSettings = (Get-FileHash $settings).Hash
    function Assert-ContractExtensionVersion([string]$Expected) {
        $list = code --user-data-dir $profile --extensions-dir $extensions --list-extensions --show-versions
        if ($LASTEXITCODE) { throw 'Could not list test extensions.' }
        $actual = @($list | Where-Object { $_ -like 'code-framework.codecontract@*' })
        if (($actual -join ',') -ne $Expected) { throw "Expected '$Expected', found '$actual'." }
        if ((Get-FileHash $settings).Hash -ne $originalSettings) { throw 'Test profile settings changed.' }
    }
    if ($UpgradeFrom) {
        $previous = "$PSScriptRoot/bin/$UpgradeFrom/CodeContract.VSCode.vsix"
        if ($UpgradeFrom -ge [version]$version -or !(Test-Path -LiteralPath $previous)) { throw 'Specify an earlier local package version.' }
        code --user-data-dir $profile --extensions-dir $extensions --install-extension $previous --force
        if ($LASTEXITCODE) { throw 'Baseline extension installation failed.' }
        Assert-ContractExtensionVersion "code-framework.codecontract@$UpgradeFrom"
    }
    code --user-data-dir $profile --extensions-dir $extensions --install-extension $vsix --force
    if ($LASTEXITCODE) { throw 'Test install failed.' }
    Assert-ContractExtensionVersion "code-framework.codecontract@$version"
    $ext = Join-Path $extensions "code-framework.codecontract-$version"
    $installed = (Get-ChildItem -LiteralPath $ext -File -Recurse | Measure-Object Length -Sum).Sum
    if (!$installed) { throw 'Missing installed extension.' }
    Write-Host "VS Code installed bytes $installed"
    $fixture = "$sandbox/sample"
    foreach ($name in 'Sample.Contracts','Sample.Services.Implementation') {
        [void][IO.Directory]::CreateDirectory("$fixture/$name")
        Copy-Item "$PSScriptRoot/../$name/$name.csproj" "$fixture/$name"
    }
    Copy-Item "$PSScriptRoot/../Sample.Contracts/ISampleDslService.codecontract" "$fixture/Sample.Contracts"
    Copy-Item "$PSScriptRoot/../Sample.Services.Implementation/SampleDslService.cs" "$fixture/Sample.Services.Implementation"
    code --user-data-dir $profile --extensions-dir $extensions "--extensionDevelopmentPath=$ext" "--extensionTestsPath=$PSScriptRoot/Tests/host.cjs" --disable-extensions --disable-workspace-trust --wait $fixture
    if ($LASTEXITCODE) { throw 'Test host failed.' }
    $passed = Get-ChildItem "$profile/logs" -Filter renderer.log -Recurse | Select-String -SimpleMatch 'Contract host passed.'
    if (!$passed) { throw "Missing successful host check. Inspect $profile/logs." }
    code --user-data-dir $profile --extensions-dir $extensions --uninstall-extension code-framework.codecontract
    if ($LASTEXITCODE) { throw 'Test uninstall failed.' }
    Assert-ContractExtensionVersion ''
    dotnet build $project --no-restore -t:Rebuild -v:q -clp:ErrorsOnly
    if ($LASTEXITCODE) { throw 'Sample CLI rebuild after removal failed.' }
}
[ordered]@{
    version = $version
    verifiedUtc = [DateTime]::UtcNow.ToString('o')
    packages = $artifacts
    visualStudioAdapter = $true
    vsCodeHost = [bool]$VSCodeHost
    upgradedFrom = if ($UpgradeFrom) { $UpgradeFrom.ToString() }
    installedVSCodeBytes = if ($VSCodeHost) { $installed }
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$PSScriptRoot/bin/$version/verification.json" -Encoding utf8
