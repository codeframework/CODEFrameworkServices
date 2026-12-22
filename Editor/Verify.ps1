param([switch]$SkipBuild, [switch]$VSCodeHost)
$ErrorActionPreference = 'Stop'
if (!$SkipBuild) { & "$PSScriptRoot/Package.ps1" }
$version = ([xml](Get-Content "$PSScriptRoot/VisualStudio/extension.vsixmanifest" -Raw)).PackageManifest.Metadata.Identity.Version
foreach ($target in 'VSCode','VisualStudio') {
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
        if ($manifest.PackageManifest.Metadata.Identity.Version -ne $version) { throw 'Version mismatch.' }
        $bytes = ($zip.Entries | Measure-Object Length -Sum).Sum
        if ($bytes -gt 16MB -or (Get-Item $path).Length -gt 6MB) { throw 'Review package size before releasing.' }
        [pscustomobject]@{Target=$target;Version=$version;Archive=(Get-Item $path).Length;Expanded=$bytes;SHA256=(Get-FileHash $path).Hash}
    } finally { $zip.Dispose() }
}
powershell.exe -NoProfile -File "$PSScriptRoot/Tests/VisualStudio.ps1"
if ($LASTEXITCODE) { throw 'Visual Studio adapter checks failed.' }
node --test "$PSScriptRoot/Tests/protocol.cjs"
if ($LASTEXITCODE) { throw 'Protocol checks failed.' }
node "$PSScriptRoot/Tests/performance.cjs"
if ($LASTEXITCODE) { throw 'Performance checks failed.' }
if ($VSCodeHost) {
    $sandbox = Join-Path $PSScriptRoot "obj/host-$([Guid]::NewGuid())"
    $profile = "$sandbox/profile"
    $extensions = "$sandbox/extensions"
    $vsix = "$PSScriptRoot/bin/CodeContract.VSCode.vsix"
    code --user-data-dir $profile --extensions-dir $extensions --install-extension $vsix --force
    if ($LASTEXITCODE) { throw 'Test install failed.' }
    $ext = Join-Path $extensions "code-framework.codecontract-$version"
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
}
