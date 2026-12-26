param([string]$Version = '', [switch]$NoPause)
$ErrorActionPreference = 'Stop'
try {
    $output = Join-Path $PSScriptRoot 'artifacts'
    $package = Join-Path $output 'ReVerse.Bot'
    if (Test-Path $package) { Remove-Item $package -Recurse -Force }
    $options = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-nologo', '-v', 'q', '-o', $package,
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=None', '-p:DebugSymbols=false')
    if ($Version) { $options += "-p:Version=$Version" }
    & dotnet publish "$PSScriptRoot/src/ReVerse.Bot/ReVerse.Bot.csproj" @options
    if ($LASTEXITCODE -ne 0) { throw "publish failed with exit code $LASTEXITCODE" }
    Copy-Item "$PSScriptRoot/README.md", "$PSScriptRoot/LICENSE", "$PSScriptRoot/THIRD-PARTY-NOTICES.md" $package
    Compress-Archive -Path "$package/*" -DestinationPath "$output/ReVerse.Bot-win-x64.zip" -Force
    Write-Host "built $package\ReVerse.Bot.exe and $output\ReVerse.Bot-win-x64.zip"
    $code = 0
}
catch { Write-Host "ERROR: $_"; $code = 1 }
if (-not $NoPause -and -not [Console]::IsInputRedirected) { Read-Host 'Press Enter to close' | Out-Null }
exit $code
