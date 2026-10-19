# adds [Icon] attributes (Editor/PURR/Icons) to PURR's components, volume components and assets that have none
$map = @{
    'Clouds\PurrVolumetricClouds.cs' = 'PurrClouds'
    'Fog\PurrLocalVolumetricFog.cs' = 'PurrLocalFog'
    'Reflections\PurrPlanarReflectionProbe.cs' = 'PurrPlanar'
    'Samples\PurrSampleFloater.cs' = 'PurrWater'
    'Samples\PurrSampleNote.cs' = 'PurrCat'
    'Samples\PurrSampleTurntable.cs' = 'PurrCat'
    'Shadows\PurrRtao.cs' = 'PurrRayTracing'
    'Shadows\PurrRtShadows.cs' = 'PurrRayTracing'
    'Subsurface\PurrDiffusionProfile.cs' = 'PurrSubsurface'
    'Subsurface\PurrSubsurfaceScattering.cs' = 'PurrSubsurface'
    'Water\PurrUnderwater.cs' = 'PurrUnderwater'
    'Water\PurrWaterDrops.cs' = 'PurrWaterDrops'
    'Water\PurrWaterSurface.cs' = 'PurrWater'
}
$root = Join-Path $PSScriptRoot '..\..\Runtime\PURR'
foreach ($k in $map.Keys) {
    $p = Join-Path $root $k
    $lines = [IO.File]::ReadAllLines($p)
    if (($lines -join "`n") -match '\[Icon\(') { "skip $k"; continue }
    $i = 0
    for (; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '(VolumeComponentMenu|AddComponentMenu|CreateAssetMenu)\(') { break } }
    if ($i -ge $lines.Count) { "no menu in $k"; continue }
    $indent = [regex]::Match($lines[$i], '^\s*').Value
    $attr = $indent + '[Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/' + $map[$k] + '.png")]'
    $out = New-Object System.Collections.Generic.List[string]
    $out.AddRange([string[]]$lines[0..($i - 1)])
    $out.Add($attr)
    $out.AddRange([string[]]$lines[$i..($lines.Count - 1)])
    $nl = if ((Get-Content $p -Raw) -match "`r`n") { "`r`n" } else { "`n" }
    [IO.File]::WriteAllText($p, ($out -join $nl) + $nl, (New-Object Text.UTF8Encoding $false))
    "icon $($map[$k]) -> $k (line $($i + 1))"
}
