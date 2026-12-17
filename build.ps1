param([string]$UE4SSZip)
$ErrorActionPreference='Stop'
$archiveName='UE4SS_v4.0.0-45-gba9c1253.zip'
$expected='96df14849a4416dfda544eb3bc4ee40aca6eff09682b7615a079dda0dd44fd1f'
$cache=Join-Path $PSScriptRoot '.deps'
New-Item -Path $cache -ItemType Directory -Force | Out-Null
if (!$UE4SSZip) {
    $UE4SSZip=Join-Path $cache $archiveName
    if (!(Test-Path -LiteralPath $UE4SSZip -PathType Leaf)) {
        $url="https://github.com/UE4SS-RE/RE-UE4SS/releases/download/experimental2/$archiveName"
        $download=Join-Path $cache "$archiveName.partial"
        Invoke-WebRequest -Uri $url -OutFile $download -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $expected) {
            throw "Unexpected UE4SS download. Supply the pinned archive with -UE4SSZip."
        }
        Copy-Item -LiteralPath $download -Destination $UE4SSZip
        Remove-Item -LiteralPath $download
    }
}
$UE4SSZip=(Resolve-Path -LiteralPath $UE4SSZip).Path
if ((Get-FileHash -LiteralPath $UE4SSZip -Algorithm SHA256).Hash -ne $expected) {
    throw "SHA-256 mismatch. Expected $archiveName."
}
$src=Join-Path $cache 'release'
Expand-Archive -LiteralPath $UE4SSZip -DestinationPath $src -Force
Push-Location $PSScriptRoot
try {
lua Tests/bridge_test.lua Tests/Fixtures
if ($LASTEXITCODE) {throw "Lua adapter test failed"}
$dest=Join-Path $PSScriptRoot 'out'
dotnet publish PukeyPilot.csproj -c Release -o $dest
if ($LASTEXITCODE) {throw "publish failed"}
$run=Join-Path $dest Runtime
$ue=Join-Path $run ue4ss
$scripts=Join-Path $ue 'Mods\PukeyPilot\Scripts'
New-Item -ItemType Directory -Force -Path $scripts | Out-Null
Copy-Item "$src\dwmapi.dll" $run
Copy-Item "$src\ue4ss\UE4SS.dll","$src\ue4ss\LICENSE","$src\ue4ss\UE4SS-settings.ini" $ue
New-Item -ItemType Directory -Force -Path "$ue\UE4SS_SDK_Backends" | Out-Null
Copy-Item "$src\ue4ss\UE4SS_SDK_Backends\UE4SS.json" "$ue\UE4SS_SDK_Backends"
Set-Content "$ue\Mods\mods.txt" 'PukeyPilot : 1' -Encoding ASCII
Set-Content "$ue\PukeyPilot.runtime" 'PukeyPilot 4150720' -Encoding ASCII
Copy-Item Bridge\main.lua $scripts
Copy-Item -Path *.md -Destination $dest
Copy-Item -LiteralPath LICENSE -Destination $dest
$test=Start-Process "$dest\PukeyPilot.exe" -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
Get-Content "$dest\self-test.txt"
if ($test.ExitCode) {throw "self-test failed"}
} finally {Pop-Location}
