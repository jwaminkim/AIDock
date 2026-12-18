# 배포용 단일 exe를 publish\AIDock.exe로 만든다. 받는 PC에 .NET이 없어도 실행된다.
# exe 내부 압축은 실행 중 메모리를 크게 늘리므로 쓰지 않는다. 전달할 때는 zip으로 압축한다.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$bridgeOut = Join-Path $root 'src\AIDock.ClaudeBridge\bin\bridge'
$common = '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:DebugType=none'

dotnet publish "$root\src\AIDock.ClaudeBridge" @common -p:PublishTrimmed=true -o $bridgeOut
if ($LASTEXITCODE) { throw 'ClaudeBridge 빌드 실패' }

dotnet publish "$root\src\AIDock.App" @common -p:IncludeNativeLibrariesForSelfExtract=true `
    "-p:BridgeExe=$bridgeOut\ClaudeBridge.exe" -o "$root\publish"
if ($LASTEXITCODE) { throw 'AIDock 빌드 실패' }

Get-ChildItem "$root\publish" | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
