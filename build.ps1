# Build Grapple: native launch hook, DLL shims, then the single-file .NET app.
$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Push-Location $root
try {
    foreach ($tool in "rustc", "python", "gcc", "dotnet") {
        if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
            throw "Required tool not found: $tool"
        }
    }

    New-Item -ItemType Directory -Force -Path "native\artifacts" | Out-Null

    Write-Host "Building launch hook..."
    rustc --edition=2021 -O -C panic=abort "native\Grapple.Hook\main.rs" `
        -o "native\artifacts\Grapple.Hook.exe"
    if ($LASTEXITCODE -ne 0) { throw "rustc failed." }
    Remove-Item "native\artifacts\Grapple.Hook.pdb" -Force -ErrorAction SilentlyContinue

    Write-Host "Building DLL shims..."
    python "tools\gen_shim_defs.py"
    if ($LASTEXITCODE -ne 0) { throw "DLL shim build failed." }

    Write-Host "Publishing Grapple.exe..."
    dotnet publish "native\Grapple\Grapple.csproj" `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None -p:DebugSymbols=false `
        -o "dist"
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (is Grapple.exe still running?)." }
    Remove-Item "dist\Grapple.pdb" -Force -ErrorAction SilentlyContinue

    $exe = Get-Item "dist\Grapple.exe"
    Write-Host ("Done: {0} ({1:N0} bytes)" -f $exe.FullName, $exe.Length)
}
finally {
    Pop-Location
}
