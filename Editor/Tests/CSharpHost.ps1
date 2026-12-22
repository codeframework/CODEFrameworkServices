param([string]$Extensions = (Join-Path $HOME '.vscode/extensions'), [switch]$UndoOnly)

$ErrorActionPreference = 'Stop'
$editor = Split-Path $PSScriptRoot
$repo = Split-Path $editor
$work = Join-Path $editor "obj/csharp-$([guid]::NewGuid())"
$solution = "$work/sample"
$project = "$solution/Orders"
$profile = "$work/profile"
$packages = "$work/extensions"
$version = ([xml](Get-Content "$editor/VisualStudio/extension.vsixmanifest" -Raw)).PackageManifest.Metadata.Identity.Version
$vsix = "$editor/bin/$version/CodeContract.VSCode.vsix"
if (!(Test-Path -LiteralPath $vsix)) { throw 'Build the current VS Code package first.' }

function Find-LocalExtension([string]$Id) {
    $found = Get-ChildItem -LiteralPath $Extensions -Directory -Filter "$Id-*" | Where-Object {
        $metadata = Get-Content -LiteralPath "$($_.FullName)/package.json" -Raw | ConvertFrom-Json -AsHashtable
        "$($metadata.publisher).$($metadata.name)" -eq $Id
    } | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if (!$found) { throw "Missing local $Id. This test does not install dependencies." }
    return $found.FullName
}

[void][IO.Directory]::CreateDirectory($packages)
if (!$UndoOnly) {
    $csharp = Find-LocalExtension 'ms-dotnettools.csharp'
    $runtime = Find-LocalExtension 'ms-dotnettools.vscode-dotnet-runtime'
    Copy-Item -LiteralPath $runtime -Destination $packages -Recurse
}
[void][IO.Directory]::CreateDirectory("$profile/User")
[void][IO.Directory]::CreateDirectory("$project/lib")
[void][IO.Directory]::CreateDirectory("$solution/Client")
@{
    'extensions.autoUpdate' = $false
    'extensions.autoCheckUpdates' = $false
    'telemetry.telemetryLevel' = 'off'
    'dotnetAcquisitionExtension.existingDotnetPath' = @(@{extensionId='ms-dotnettools.csharp'; path=(Get-Command dotnet).Source})
} | ConvertTo-Json -Depth 4 | Set-Content "$profile/User/settings.json"

dotnet build "$repo/Sample.Contracts" -c Release -p:NuGetAudit=false -p:CopyLocalLockFileAssemblies=true -v:q -clp:ErrorsOnly
if ($LASTEXITCODE) { throw 'Build the sample and analyzer before running this check.' }
$cli = @('--user-data-dir', $profile, '--extensions-dir', $packages)
code @cli --install-extension $vsix --force
if ($LASTEXITCODE) { throw 'Isolated DSL installation failed.' }
$extension = "$packages/code-framework.codecontract-$version"
Copy-Item "$repo/CODE.Framework.Services.Contracts/bin/Release/netstandard2.0/CODE.Framework.Services.Contracts.dll",
    "$repo/Sample.Contracts/bin/Release/netstandard2.0/System.ServiceModel.Primitives.dll",
    "$repo/CODE.Framework.Services.Dsl/bin/Release/netstandard2.0/CODE.Framework.Services.Dsl.dll",
    "$extension/Server/Markdig.dll" "$project/lib"

@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <Analyzer Include="lib/CODE.Framework.Services.Dsl.dll" />
    <Analyzer Include="lib/Markdig.dll" />
    <Reference Include="CODE.Framework.Services.Contracts" HintPath="lib/CODE.Framework.Services.Contracts.dll" />
    <Reference Include="System.ServiceModel.Primitives" HintPath="lib/System.ServiceModel.Primitives.dll" />
    <AdditionalFiles Include="*.codecontract" />
  </ItemGroup>
</Project>
'@ | Set-Content "$project/Orders.csproj"
'<configuration><packageSources><clear/></packageSources></configuration>' | Set-Content "$solution/NuGet.Config"
'data Customer { int Id; }' | Set-Content "$project/Customer.codecontract"
'data Stock { int Quantity; }' | Set-Content "$project/Stock.codecontract"
@'
contract IOrderService {
    GetOrder;
    DetailsResponse GetDetails(DetailsRequest);
}
data GetOrderRequest { }
data GetOrderResponse { }
data DetailsRequest { }
data DetailsResponse { }
'@ | Set-Content "$project/Service.codecontract"
@'
using System.Threading.Tasks;

namespace Orders;

public class OrderService : IOrderService
{
    public Task<GetOrderResponse> GetOrder(GetOrderRequest request) => Task.FromResult(new GetOrderResponse());

    public Task<DetailsResponse> GetDetails(DetailsRequest request) => Task.FromResult(new DetailsResponse());
}
'@ | Set-Content "$project/OrderService.cs"
@'
namespace Orders;

public class Invoice
{
    public int Amount { get; set; }
}
'@ | Set-Content "$project/Invoice.cs"
@'
namespace Orders;

public class Reader
{
    public int Read(Customer customer, Invoice invoice) => customer.Id + invoice.Amount;
}
'@ | ForEach-Object { [IO.File]::WriteAllText("$project/Reader.cs", $_.Replace("`r`n", "`n") + "`r`n") }
'<Solution><Project Path="Orders/Orders.csproj"/><Project Path="Client/Client.csproj"/></Solution>' | Set-Content "$solution/Orders.slnx"
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Orders/Orders.csproj" />
  </ItemGroup>
</Project>
'@ | Set-Content "$solution/Client/Client.csproj"
@'
namespace Client;

public class View
{
    public Orders.Customer Current { get; set; }
}
'@ | Set-Content "$solution/Client/View.cs"
@'
using Orders;
using System.Threading.Tasks;

namespace Client;

public class Caller
{
    public Task<GetOrderResponse> Read(IOrderService service) => service.GetOrder(new GetOrderRequest());

    public Task<DetailsResponse> Load(IOrderService service) => service.GetDetails(new DetailsRequest());
}
'@ | Set-Content "$solution/Client/Caller.cs"
@'
namespace Client;

public class Inventory
{
    public int Available(Orders.Stock item) => item.Quantity;
}
'@ | Set-Content "$solution/Client/Inventory.cs"
dotnet build "$solution/Orders.slnx" -v:q -clp:ErrorsOnly
if ($LASTEXITCODE) { throw 'C# host fixture failed to compile.' }

$hostArgs = @("--extensionDevelopmentPath=$extension")
if (!$UndoOnly) { $hostArgs += "--extensionDevelopmentPath=$csharp" }
code @cli @hostArgs "--extensionTestsPath=$PSScriptRoot/csharp-host.cjs" --disable-workspace-trust --wait $solution
if ($LASTEXITCODE) { throw "C# host failed. Inspect $profile/logs." }
$markers = @('Cross-language undo passed.', 'Cross-project undo passed.', 'Saved operation undo passed.', 'Closed tab undo passed.')
if (!$UndoOnly) { $markers += 'C# coexistence passed.' }
foreach ($marker in $markers) {
    $result = Get-ChildItem "$profile/logs" -Filter renderer.log -Recurse | Select-String -SimpleMatch $marker
    if (!$result) { throw "Missing '$marker' result. Inspect $profile/logs." }
    $result.Line
}
code @cli --uninstall-extension code-framework.codecontract
if ($LASTEXITCODE) { throw 'Isolated DSL removal failed.' }
