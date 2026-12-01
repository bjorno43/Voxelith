param([string]$Binary = 'bin/Release/net10.0/Voxelith.dll',
      [Parameter(Mandatory)][string]$OutputDirectory,
      [ValidateRange(1,10)][int]$Repeats = 3)
$ErrorActionPreference = 'Stop'
$directory = New-Item -ItemType Directory -Path $OutputDirectory -Force
foreach ($repeat in 1..$Repeats) {
    foreach ($count in 8,256,4096) {
        foreach ($mode in 'cpu','gpu') {
            $result = & dotnet exec $Binary --material-gpu-study $count $mode
            if ($LASTEXITCODE -ne 0) { throw "Material fixture failed ($count, $mode)" }
            $row = $result | Where-Object { $_ -like '{*' } | Select-Object -Last 1
            if (!$row -or ($row | ConvertFrom-Json).VisibleIdentities -ne $count) { throw 'Incomplete color readback.' }
            Set-Content -LiteralPath (Join-Path $directory "$mode-$count-$repeat.json") -Value $row
        }
    }
    Write-Output "GPU matrix repetition $repeat completed"
}
