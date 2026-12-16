param([int]$Seconds = 20)

# Measures the 3D-engine GPU usage per process (the same number Task Manager shows) WITHOUT needing Task Manager on screen,
# so the mouse can stay over a normal window while measuring.

Write-Host ''
Write-Host ('Measuring GPU 3D usage for ' + $Seconds + ' seconds.')
Write-Host 'Move the mouse at a steady speed over an ordinary window (NOT Task Manager) until this finishes.'
Write-Host ''

try {
    $samples = Get-Counter -Counter '\GPU Engine(*)\Utilization Percentage' -SampleInterval 1 -MaxSamples $Seconds -ErrorAction Stop
}
catch {
    Write-Host 'Could not read the GPU counters. This needs Windows 10 (1709 or newer) with an English display language.'
    Write-Host $_
    exit 1
}

$names = @{}
$sum = @{}
$max = @{}
$total = @($samples).Count

foreach ($s in $samples) {
    $sec = @{}
    foreach ($c in $s.CounterSamples) {
        if ($c.InstanceName -match 'pid_(\d+)_.*engtype_3D') {
            $procId = [int]$Matches[1]
            if (-not $names.ContainsKey($procId)) {
                try { $names[$procId] = (Get-Process -Id $procId -ErrorAction Stop).ProcessName }
                catch { $names[$procId] = ('pid' + $procId) }
            }
            $n = $names[$procId]
            if (-not $sec.ContainsKey($n)) { $sec[$n] = 0.0 }
            $sec[$n] += $c.CookedValue
        }
    }
    foreach ($n in $sec.Keys) {
        if (-not $sum.ContainsKey($n)) { $sum[$n] = 0.0; $max[$n] = 0.0 }
        $sum[$n] += $sec[$n]
        if ($sec[$n] -gt $max[$n]) { $max[$n] = $sec[$n] }
    }
}

Write-Host 'Results (3D engine, average over the whole run / highest single second):'
Write-Host ''
$rows = foreach ($n in $sum.Keys) { [pscustomobject]@{ Name = $n; Avg = $sum[$n] / [math]::Max(1, $total); Max = $max[$n] } }
foreach ($r in ($rows | Sort-Object Avg -Descending | Select-Object -First 8)) {
    Write-Host ('{0,-24} avg {1,6:N1} %    max {2,6:N1} %' -f $r.Name, $r.Avg, $r.Max)
}
Write-Host ''
Write-Host 'Send me the dwm and MouseGhost lines.'
