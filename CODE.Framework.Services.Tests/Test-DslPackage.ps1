param(
    [string]$BuildConfiguration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$testId = [Guid]::NewGuid().ToString('N').Substring(0, 8)
$version = "0.0.0-smoke-$testId"
$work = Join-Path $repo "obj/dsl-package-$testId"
$feed = Join-Path $work 'feed'
$packages = Join-Path $work 'packages'
$contracts = Join-Path $work 'Contracts'
$client = Join-Path $work 'Client'
$consumerProject = Join-Path $client 'Client.csproj'

function Invoke-DotNet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed with exit code $LASTEXITCODE." }
}

function Write-Fixture($Path, $Content) {
    [void][IO.Directory]::CreateDirectory((Split-Path $Path -Parent))
    [IO.File]::WriteAllText($Path, $Content)
}

[void][IO.Directory]::CreateDirectory($feed)
foreach ($name in @('CODE.Framework.Services.Contracts', 'CODE.Framework.Services.Dsl')) {
    $project = Join-Path $repo "$name/$name.csproj"
    Invoke-DotNet build $project -c $BuildConfiguration --no-restore --disable-build-servers '-p:GeneratePackageOnBuild=false'
    Invoke-DotNet pack $project -c $BuildConfiguration --output $feed --no-build --disable-build-servers "-p:PackageVersion=$version"
}

$globalPackagesOutput = Invoke-DotNet nuget locals global-packages --list
$globalPackages = ($globalPackagesOutput | Where-Object { $_ -like 'global-packages:*' } | Select-Object -Last 1) -replace '^global-packages:\s*', ''
if (-not $globalPackages -or -not (Test-Path -LiteralPath $globalPackages)) { throw 'Could not locate the restored NuGet dependency cache.' }
$config = Join-Path $work 'NuGet.Config'
Write-Fixture $config @"
<configuration>
  <packageSources>
    <clear />
    <add key="smoke" value="$([Security.SecurityElement]::Escape($feed))" />
    <add key="restored" value="$([Security.SecurityElement]::Escape($globalPackages))" />
  </packageSources>
</configuration>
"@

$contractProject = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <RootNamespace>Packaged.Contracts</RootNamespace>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <PackageIcon></PackageIcon>
    <CodeContractFileExcludes>Skipped/**/*.codecontract</CodeContractFileExcludes>
    <DefaultItemExcludes>$(DefaultItemExcludes);Excluded/**</DefaultItemExcludes>
    <WarningsAsErrors>CS8032;CS8784;CS8785;CS9057</WarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="CODE.Framework.Services.Contracts" Version="__VERSION__" />
    <PackageReference Include="CODE.Framework.Services.Dsl" Version="__VERSION__" PrivateAssets="all" />
    <AdditionalFiles Include="$(MSBuildProjectDirectory)/Explicit.codecontract" />
    <AdditionalFiles Include="Nested/Service.codecontract" Condition="'$(EnableDefaultCodeContractItems)' == 'false'" />
  </ItemGroup>
</Project>
'@
Write-Fixture (Join-Path $contracts 'Contracts.csproj') ($contractProject.Replace('__VERSION__', $version))
Write-Fixture (Join-Path $contracts 'Nested/Service.codecontract') @'
contract IPackageService

description: Returns the **packaged** response.
{ ExplicitMarker[] Items } Get({ v1.0.1 int Offset });
'@
Write-Fixture (Join-Path $contracts 'Explicit.codecontract') 'data ExplicitMarker'
foreach ($path in @('obj/Stale.codecontract','bin/Stale.codecontract','Skipped/Stale.codecontract','Excluded/Stale.codecontract')) {
    Write-Fixture (Join-Path $contracts $path) 'must not be compiled'
}

Write-Fixture $consumerProject @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Contracts/Contracts.csproj" />
  </ItemGroup>
</Project>
'@
Write-Fixture (Join-Path $client 'Program.cs') @'
using System;
using System.Linq;
using CODE.Framework.Services.Contracts;
using Packaged.Contracts;

var operation = typeof(IPackageService).GetMethod("Get");
var description = operation.GetCustomAttributes(typeof(DescriptionAttribute), false).Cast<DescriptionAttribute>().Single();
var version = typeof(GetRequest).GetProperty("Offset").GetCustomAttributes(typeof(AddedInVersionAttribute), false).Cast<AddedInVersionAttribute>().Single();
if (description.Description != "Returns the packaged response." || version.Version != "1.0.1" || new GetRequest().Offset != 0 || new GetResponse().Items.Count != 0)
    throw new InvalidOperationException("Generated service metadata or defaults are incorrect.");
'@
Write-Fixture (Join-Path $client 'Standalone.codecontract') 'must not be compiled'

Write-Fixture (Join-Path $work 'Directory.Build.props') '<Project />'
Push-Location $work
try {
    Invoke-DotNet restore $consumerProject --packages $packages --configfile $config --disable-build-servers '-p:NuGetAudit=false'
    $invalid = Join-Path $contracts 'Nested/Invalid.codecontract'
    Write-Fixture $invalid "data Broken {`n    UnknownType Value;`n}"
    $failure = & dotnet build (Join-Path $contracts 'Contracts.csproj') -c $BuildConfiguration --no-restore --disable-build-servers 2>&1 | Out-String
    $expectedPath = [regex]::Escape([IO.Path]::GetFullPath($invalid))
    if (!$LASTEXITCODE -or $failure -notmatch "$expectedPath\(2,\d+\): error CS0246") {
        throw "Expected the missing type diagnostic on the second contract line. $failure"
    }
    $unmapped = & dotnet build (Join-Path $contracts 'Contracts.csproj') -c $BuildConfiguration --no-restore --disable-build-servers '-p:MapCodeContractDiagnostics=false' 2>&1 | Out-String
    if (!$LASTEXITCODE -or $unmapped -notmatch '\.g\.cs\(\d+,\d+\): error CS0246') {
        throw "Expected the opt-out to retain the generated location. $unmapped"
    }
    Write-Fixture $invalid 'data Fixed { int Value; }'
    Invoke-DotNet build $consumerProject --no-restore --disable-build-servers '-m:1' -c $BuildConfiguration
    Invoke-DotNet (Join-Path $client "bin/$BuildConfiguration/net10.0/Client.dll")
    $index = Join-Path $contracts 'obj/Contracts.csproj.netstandard2.0.codecontract.inputs'
    $inputs = Get-Content -LiteralPath $index -ErrorAction Stop
    $selected = @($inputs | Where-Object { $_.StartsWith('Contract|') })
    if ($selected.Count -ne 3 -or $selected -match 'Stale' -or $inputs -match 'VerifyCodeDsl' -or $inputs -notcontains 'Namespace|Packaged.Contracts') {
        throw "Unexpected editor inputs in $index. $selected"
    }

    Write-Fixture (Join-Path $contracts 'ManualOnly.codecontract') 'must not be compiled'
    Invoke-DotNet build $consumerProject --no-restore --disable-build-servers '-m:1' -c $BuildConfiguration '-p:EnableDefaultCodeContractItems=false'
    $manual = @(Get-Content -LiteralPath $index | Where-Object { $_.StartsWith('Contract|') })
    if ($manual.Count -ne 2 -or $manual -match 'Invalid|ManualOnly') { throw 'The editor index retained excluded files.' }

    $deps = Get-Content (Join-Path $client "bin/$BuildConfiguration/net10.0/Client.deps.json") -Raw
    if ($deps -match '"(?:CODE\.Framework\.Services\.Dsl|Markdig)/') { throw 'Generator assemblies appeared in downstream runtime dependencies.' }

    Invoke-DotNet pack (Join-Path $contracts 'Contracts.csproj') -c $BuildConfiguration --no-build --disable-build-servers --output $work "-p:PackageId=Packaged.Contracts" "-p:PackageVersion=$version"
    $package = [IO.Compression.ZipFile]::OpenRead((Join-Path $work "Packaged.Contracts.$version.nupkg"))
    try {
        $entry = $package.GetEntry('lib/netstandard2.0/Contracts.xml')
        if (-not $entry) { throw 'The packed contract is missing its IntelliSense XML file.' }
        $reader = [IO.StreamReader]::new($entry.Open())
        try {
            [xml]$documentation = $reader.ReadToEnd()
            $summary = $documentation.SelectSingleNode("//member[@name='P:Packaged.Contracts.GetRequest.Offset']/summary")
            if ($summary.InnerText -ne 'Added in v1.0.1.') { throw 'The packed IntelliSense XML is missing the property version.' }
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $package.Dispose()
    }

    # Exercise the packed contracts as a NuGet dependency, without a project reference.
    Copy-Item -LiteralPath (Join-Path $work "Packaged.Contracts.$version.nupkg") -Destination $feed
    $clientXml = (Get-Content $consumerProject -Raw).Replace('<ProjectReference Include="../Contracts/Contracts.csproj" />', ('<PackageReference Include="Packaged.Contracts" Version="' + $version + '" />'))
    Write-Fixture $consumerProject $clientXml
    Invoke-DotNet restore $consumerProject --packages $packages --configfile $config --disable-build-servers '-p:NuGetAudit=false'
    Invoke-DotNet build $consumerProject --no-restore --disable-build-servers '-m:1' -c $BuildConfiguration '-t:Rebuild'
    Invoke-DotNet (Join-Path $client "bin/$BuildConfiguration/net10.0/Client.dll")
    if ((Get-Content (Join-Path $client 'obj/project.assets.json') -Raw) -match '"(?:CODE\.Framework\.Services\.Dsl|Markdig)/') {
        throw 'The contracts NuGet package leaked build dependencies.'
    }

    $probe = Join-Path $work 'Probe'
    $project = Join-Path $probe 'Probe.csproj'
    Write-Fixture $project (@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFrameworks>netstandard2.0;net10.0</TargetFrameworks>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="CODE.Framework.Services.Contracts" Version="__VERSION__" />
    <PackageReference Include="CODE.Framework.Services.Dsl" Version="__VERSION__" PrivateAssets="all" />
  </ItemGroup>
  <Target Name="BreakRegistration" BeforeTargets="PrepareCodeFrameworkDsl">
    <ItemGroup>
      <Analyzer Remove="@(Analyzer)" Condition="'$(Break)' == 'Registration'" />
      <AdditionalFiles Remove="@(AdditionalFiles)" Condition="'$(Break)' == 'Input'" />
    </ItemGroup>
  </Target>
  <Target Name="PreventExecution" AfterTargets="ValidateCodeFrameworkDsl" Condition="'$(Break)' == 'Execution'">
    <ItemGroup>
      <Analyzer Remove="@(Analyzer)" />
    </ItemGroup>
  </Target>
</Project>
'@).Replace('__VERSION__', $version)
    Invoke-DotNet restore $project --packages $packages --configfile $config --disable-build-servers '-p:NuGetAudit=false'
    function Test-Build([string]$Expected, [string[]]$Options = @()) {
        $log = & dotnet build $project --no-restore --disable-build-servers '-m:1' -c $BuildConfiguration -f netstandard2.0 @Options 2>&1 | Out-String
        if ($Expected) {
            if (!$LASTEXITCODE -or $log -notmatch $Expected) { throw "Expected $Expected. $log" }
        }
        elseif ($LASTEXITCODE) { throw $log }
    }
    function Get-Contracts($Framework = 'netstandard2.0') {
        Get-ChildItem (Join-Path $probe "obj/$BuildConfiguration/$Framework/generated") -Recurse -Filter 'Contract.*.g.cs' -ErrorAction SilentlyContinue
    }
    Test-Build
    $inputFile = Join-Path $probe 'First.codecontract'
    Write-Fixture $inputFile 'invalid syntax'
    Test-Build 'CODESVC001'
    Test-Build '' @('-p:EnableDefaultCodeContractItems=false')
    Write-Fixture $inputFile 'data Example { int[] Numbers; }'
    Test-Build '' @('-p:RunAnalyzers=false', '-p:RunAnalyzersDuringBuild=false')
    $original = @(Get-Contracts)
    if ($original.Count -ne 1 -or (Get-Content $original[0] -Raw) -notmatch 'class Example') { throw 'Missing inspection copy.' }
    Test-Build
    if (@(Get-Contracts).Count -ne 1) { throw 'Incremental build lost inspection copy.' }
    Test-Build 'CODEDSL001' @('-p:NETCoreSdkVersion=8.0.412')
    $oldSdk = dotnet --list-sdks | Where-Object { $_ -match '^8\.\d+\.\d+ \[' } | Select-Object -Last 1
    if ($oldSdk -match '^(\S+) \[(.+)\]') {
        Test-Build 'CODEDSL002' @("-p:CscToolPath=$($Matches[2])/$($Matches[1])/Roslyn/bincore")
    }
    Test-Build 'CODEDSL005' @('-p:Break=Registration')
    Test-Build 'CODEDSL007' @('-p:Break=Input')
    Test-Build 'CODEDSL006' @('-p:SkipCompilerExecution=true')
    Test-Build 'error CS\d+.*CODEDSL006_' @('-p:Break=Execution', '-t:Rebuild', '-p:CodeFrameworkDslEmitGeneratedFiles=false')
    Test-Build '' @('-t:Compile', '-p:DesignTimeBuild=true', '-p:SkipCompilerExecution=true', '-p:Break=Registration')
    $assets = Join-Path $packages "code.framework.services.dsl/$version/analyzers/dotnet/cs"
    foreach ($name in 'CODE.Framework.Services.Dsl.dll','Markdig.dll') {
        $path = Join-Path $assets $name
        $code = if ($name -eq 'Markdig.dll') { 'CODEDSL004' } else { 'CODEDSL003' }
        $bytes = [IO.File]::ReadAllBytes($path)
        try {
            Remove-Item -LiteralPath $path
            Test-Build $code
            Write-Fixture $path 'broken'
            Test-Build $code
        }
        finally { [IO.File]::WriteAllBytes($path, $bytes) }
    }

    Test-Build '' @('-p:CodeFrameworkDslEmitGeneratedFiles=false')
    if (@(Get-Contracts).Count) { throw 'Opt-out left generated files.' }
    Test-Build '' @('-p:EmitCompilerGeneratedFiles=false')
    if (@(Get-Contracts).Count) { throw 'Explicit compiler setting was ignored.' }
    Test-Build '' @('-p:CompilerGeneratedFilesOutputPath=Inspect')
    Test-Build '' @('-p:CompilerGeneratedFilesOutputPath=Inspect','-p:CodeFrameworkDslEnableValidation=false')
    if (!(Get-ChildItem (Join-Path $probe 'Inspect') -Filter 'Contract.*.g.cs' -Recurse)) { throw 'Custom output location was ignored.' }
    Invoke-DotNet build $project --no-restore --disable-build-servers '-m:1' -c $BuildConfiguration
    if (@(Get-Contracts).Count -ne 1 -or @(Get-Contracts 'net10.0').Count -ne 1) { throw 'Missing per-framework outputs.' }
    Rename-Item -LiteralPath $inputFile -NewName 'Second.codecontract'
    Test-Build
    if ((Test-Path -LiteralPath $original[0].FullName) -or @(Get-Contracts).Count -ne 1) { throw 'Rename left stale output.' }
    Remove-Item -LiteralPath (Join-Path $probe 'Second.codecontract')
    Test-Build
    if (@(Get-Contracts).Count) { throw 'Deletion left stale output.' }
    Write-Fixture $inputFile 'data Restored'
    Test-Build '' @('-t:Rebuild')
    if (@(Get-Contracts).Count -ne 1) { throw 'Rebuild failed to recreate output.' }
    Invoke-DotNet clean $project --disable-build-servers '-m:1' -c $BuildConfiguration
    if (@(Get-Contracts).Count) { throw 'Clean left stale generated contracts.' }
    Test-Build
}
finally {
    Pop-Location
}

Write-Output "Verified NuGet generator registration, automatic and explicit file inclusion, and downstream consumption. Packages are in $feed."
