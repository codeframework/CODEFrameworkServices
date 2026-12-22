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
    <LangVersion>12</LangVersion>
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
    Invoke-DotNet run --project $consumerProject --no-restore --disable-build-servers -c $BuildConfiguration
    $index = Join-Path $contracts 'obj/Contracts.csproj.netstandard2.0.codecontract.inputs'
    $inputs = Get-Content -LiteralPath $index -ErrorAction Stop
    $selected = @($inputs | Where-Object { $_.StartsWith('Contract|') })
    if ($selected.Count -ne 3 -or $selected -match 'Stale' -or $inputs -notcontains 'Namespace|Packaged.Contracts') {
        throw "Unexpected editor inputs in $index. $selected"
    }

    Write-Fixture (Join-Path $contracts 'ManualOnly.codecontract') 'must not be compiled'
    Invoke-DotNet run --project $consumerProject --no-restore --disable-build-servers -c $BuildConfiguration '-p:EnableDefaultCodeContractItems=false'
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
}
finally {
    Pop-Location
}

Write-Output "Verified NuGet generator registration, automatic and explicit file inclusion, and downstream consumption. Packages are in $feed."
