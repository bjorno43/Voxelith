param([string]$Binary = 'bin/Release/net10.0/Voxelith.dll',
      [Parameter(Mandatory)][string]$OutputDirectory,
      [ValidateRange(1,10)][int]$Repeats = 2,
      [string[]]$RendererOptions = @())
$ErrorActionPreference = 'Stop'
$directory = New-Item -ItemType Directory -Path $OutputDirectory -Force
$env:VOXELITH_SECTION_METRICS = '1'
foreach ($repeat in 1..$Repeats) {
    foreach ($world in 'flat','hills','alpine','vertical') {
        $options = if ($world -eq 'vertical') { '--volume-benchmark','--volume-lod6' }
                   else { '--compat-benchmark',$world,'volume' }
        $result = & dotnet exec $Binary @options @RendererOptions --detail-radius 3 --vertical-radius 3
        if ($LASTEXITCODE -ne 0) { throw "$world exited with $LASTEXITCODE" }
        $line = ($result | Select-String 'Results: (.+)$' | Select-Object -Last 1)
        if (!$line) { throw "Missing $world results: $result" }
        $source = $line.Matches[0].Groups[1].Value.Trim()
        Copy-Item -LiteralPath (Join-Path $source 'summary.json') -Destination (Join-Path $directory "$world-$repeat.json")
        Set-Content -LiteralPath (Join-Path $directory "$world-$repeat.path") -Value $source
        Write-Output "$world $repeat completed"
    }
}
