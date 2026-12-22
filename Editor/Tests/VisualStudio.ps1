# Run in a separate Windows PowerShell process to load the IDE's .NET Framework assemblies.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -latest -property installationPath
if (!$vs) { throw 'Visual Studio is required.' }
$ide = "$vs/Common7/IDE"
$root = Split-Path $PSScriptRoot
$work = "$root/obj/adapter-$([guid]::NewGuid())"
[IO.Compression.ZipFile]::ExtractToDirectory("$root/bin/CodeContract.VisualStudio.vsix", $work)
foreach ($name in @(
    'PrivateAssemblies/Microsoft.VisualStudio.Validation',
    'PublicAssemblies/System.Threading.Tasks.Extensions',
    'PublicAssemblies/Microsoft.Bcl.AsyncInterfaces',
    'PublicAssemblies/Microsoft.VisualStudio.Threading.17.x/Microsoft.VisualStudio.Threading',
    'PublicAssemblies/StreamJsonRpc.2.x/StreamJsonRpc',
    'CommonExtensions/Microsoft/Editor/Microsoft.VisualStudio.CoreUtility',
    'CommonExtensions/Microsoft/Editor/Microsoft.VisualStudio.Text.Data',
    'CommonExtensions/Microsoft/Editor/Microsoft.VisualStudio.Text.Logic',
    'CommonExtensions/Microsoft/Editor/Microsoft.VisualStudio.Text.UI',
    'CommonExtensions/Microsoft/Editor/Microsoft.VisualStudio.Text.UI.Wpf',
    'CommonExtensions/Microsoft/LanguageServer/Microsoft.VisualStudio.LanguageServer.Client'
)) { [void][Reflection.Assembly]::LoadFrom("$ide/$name.dll") }
# Apply the IDE's version unification in this test process only.
$shared = [AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.Location -like "$vs*" }
$resolve = [ResolveEventHandler]{
    param($sender, $eventArgs)
    $requested = [Reflection.AssemblyName]::new($eventArgs.Name)
    foreach ($candidate in $shared) {
        if ($candidate.GetName().Name -eq $requested.Name) { return $candidate }
    }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolve)
$assembly = [Reflection.Assembly]::LoadFrom("$work/CODE.Framework.Services.Dsl.VisualStudio.dll")
if (!$assembly.GetType('CODE.Framework.Services.Dsl.VisualStudio.ContractMarginProvider', $true)) { throw 'Missing preview margin.' }
$client = [Activator]::CreateInstance($assembly.GetType('CODE.Framework.Services.Dsl.VisualStudio.Client', $true))
$connection = $client.ActivateAsync([Threading.CancellationToken]::None).GetAwaiter().GetResult()
$reader = $connection.Reader
$writer = $connection.Writer
$deadline = [Threading.CancellationTokenSource]::new(15000)

function Write-Message($Message) {
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Message | ConvertTo-Json -Compress -Depth 12))
    $header = [Text.Encoding]::ASCII.GetBytes("Content-Length: $($bytes.Length)" + [Environment]::NewLine + [Environment]::NewLine)
    $writer.Write($header, 0, $header.Length)
    $writer.Write($bytes, 0, $bytes.Length)
    $writer.Flush()
}

function Read-Bytes([int]$Size) {
    $buffer = [byte[]]::new($Size)
    $offset = 0
    while ($offset -lt $Size) {
        $task = $reader.ReadAsync($buffer, $offset, $Size - $offset, $deadline.Token)
        $task.Wait($deadline.Token)
        if (!$task.Result) { throw 'Server disconnected.' }
        $offset += $task.Result
    }
    return ,$buffer
}

function Read-Reply($Id) {
    do {
        $header = ''
        while (!$header.EndsWith([Environment]::NewLine + [Environment]::NewLine)) {
            $header += [Text.Encoding]::ASCII.GetString((Read-Bytes 1))
            if ($header.Length -gt 8192) { throw 'Invalid response header.' }
        }
        if ($header -notmatch 'Content-Length: (\d+)') { throw 'Missing length.' }
        $response = [Text.Encoding]::UTF8.GetString((Read-Bytes ([int]$Matches[1]))) | ConvertFrom-Json
    } until ($response.id -eq $Id)
    if ($response.error) { throw $response.error.message }
    return $response.result
}

try {
    Write-Message @{jsonrpc='2.0';id=1;method='initialize';params=@{capabilities=@{};initializationOptions=$client.InitializationOptions}}
    if (!(Read-Reply 1).capabilities.hoverProvider) { throw 'Missing server capabilities.' }
    Write-Message @{jsonrpc='2.0';method='initialized';params=@{}}
    $sample = (Resolve-Path "$root/../Sample.Contracts/ISampleDslService.codecontract").Path
    $uri = ([uri]$sample).AbsoluteUri
    Write-Message @{jsonrpc='2.0';method='textDocument/didOpen';params=@{textDocument=@{uri=$uri;version=1;languageId='codecontract';text=[IO.File]::ReadAllText($sample)}}}
    Write-Message @{jsonrpc='2.0';id=2;method='textDocument/contractPreview';params=@{textDocument=@{uri=$uri};routes=$false}}
    if ((Read-Reply 2) -notmatch 'interface ISampleDslService') { throw 'Generated preview failed.' }
    Write-Message @{jsonrpc='2.0';id=3;method='textDocument/contractPreview';params=@{textDocument=@{uri=$uri};routes=$true}}
    if ((Read-Reply 3) -notmatch 'POST / PUT Customer') { throw 'Route preview failed.' }
    Write-Message @{jsonrpc='2.0';id=4;method='shutdown';params=$null}
    [void](Read-Reply 4)
    Write-Message @{jsonrpc='2.0';method='exit'}
    Write-Output 'Visual Studio adapter activated the packaged server and returned both sample previews.'
}
finally {
    $writer.Dispose()
    $reader.Dispose()
    $deadline.Dispose()
}
