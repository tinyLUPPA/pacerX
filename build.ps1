# C:\Users\yusuf\.gemini\antigravity\scratch\pacerX\build.ps1
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null

# Locate zig.exe
$zig = (Get-Command zig -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -First 1)
if (-not $zig) {
    $zig = Get-ChildItem "$env:LOCALAPPDATA\Microsoft\WinGet\Packages" -Filter "zig.exe" -Recurse -ErrorAction SilentlyContinue |
        Select-Object -ExpandProperty FullName -First 1
}
if (-not $zig) {
    throw "zig.exe not found on PATH or WinGet packages."
}

$hookSrc = @(
    (Join-Path $root "src\pacerX.Hook\dllmain.cpp"),
    (Join-Path $root "src\pacerX.Hook\hook_engine.cpp")
)

Write-Host "[1/4] Building pacerX_hook64.dll (x64)..."
& $zig c++ -target x86_64-windows-gnu -shared -Wall -Wextra -Werror -O2 -std=c++17 `
    $hookSrc -lwinmm -luser32 -lkernel32 `
    -o (Join-Path $dist "pacerX_hook64.dll")
if ($LASTEXITCODE -ne 0) { throw "Failed to build pacerX_hook64.dll" }

Write-Host "[2/4] Building pacerX_hook32.dll (x86)..."
& $zig c++ -target x86-windows-gnu -shared -Wall -Wextra -Werror -O2 -std=c++17 `
    $hookSrc -lwinmm -luser32 -lkernel32 `
    -o (Join-Path $dist "pacerX_hook32.dll")
if ($LASTEXITCODE -ne 0) { throw "Failed to build pacerX_hook32.dll" }

Write-Host "[3/4] Building pacerX_bench.exe (D3D11 test target)..."
& $zig c++ -target x86_64-windows-gnu -Wall -Wextra -Werror -O2 -std=c++17 -static "-Wl,--subsystem,windows" `
    (Join-Path $root "src\pacerX.Bench\pacerX_bench.cpp") `
    -ld3d11 -ldxgi -lgdi32 -luser32 -lkernel32 `
    -o (Join-Path $dist "pacerX_bench.exe")
if ($LASTEXITCODE -ne 0) { throw "Failed to build pacerX_bench.exe" }

Write-Host "[4/4] Publishing pacerX.exe (.NET 10 WPF)..."
dotnet publish (Join-Path $root "src\pacerX.App\pacerX.csproj") `
    -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:TreatWarningsAsErrors=true -o $dist
if ($LASTEXITCODE -ne 0) { throw "Failed to publish pacerX.exe" }

Remove-Item "$dist\*.pdb", "$dist\*.lib", "$dist\pacerX.deps.json", "$dist\pacerX.dll", "$dist\pacerX.runtimeconfig.json" -ErrorAction SilentlyContinue
Write-Host "Build complete -> $dist"
Get-ChildItem $dist | Select-Object Name, Length
