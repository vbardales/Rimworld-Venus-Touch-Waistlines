<#
.SYNOPSIS
    Offline pure-byte tests for GarmentRemap (VTW_REMAP_V1 decode/encode/warp)
    and TopFit.FitPixels fallback, without starting RimWorld or Unity.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File Tests\Rule-GarmentRemap.ps1
#>

[CmdletBinding()]
param(
    [string]$ModRoot,
    [string]$SharedDir,
    [string]$ModAssembly
)

$ErrorActionPreference = 'Stop'
if (-not $ModRoot) { $ModRoot = Split-Path -Parent $PSScriptRoot }
if (-not $SharedDir) { $SharedDir = @((Join-Path $ModRoot '..\scripts'), (Join-Path $ModRoot '.github\scripts')) | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'lib\TestRunner.ps1') } | Select-Object -First 1 }
if (-not $ModAssembly) { $ModAssembly = Join-Path $ModRoot 'Mod\Assemblies\TailorMadeWaistlines.dll' }

. (Join-Path $SharedDir 'lib\TestRunner.ps1')
function Assert-That([string]$What, [bool]$Ok, [string]$Detail = '') { Write-TestResult $(if ($Ok) { 'pass' } else { 'fail' }) $What @($Detail | Where-Object { $_ }) }

if (-not (Test-Path -LiteralPath $ModAssembly)) {
    Assert-That 'Assembly exists' $false "Missing $ModAssembly"
    Complete-Tests
}

Add-Type -TypeDefinition @'
using System;

public static class GarmentRemapTestHelper
{
    public static byte[] SolidSquare(int w, int h, int x0, int y0, int x1, int y1, byte r, byte g, byte b, byte a)
    {
        var px = new byte[w * h * 4];
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * w + x) * 4;
                px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = a;
            }
        return px;
    }

    public static short[] FilledShorts(int n, short val)
    {
        var a = new short[n];
        for (int i = 0; i < n; i++) a[i] = val;
        return a;
    }

    public static byte[] FilledBytes(int n, byte val)
    {
        var a = new byte[n];
        for (int i = 0; i < n; i++) a[i] = val;
        return a;
    }

    public static int MaxDiff(byte[] a, byte[] b)
    {
        int max = 0;
        for (int i = 0; i < a.Length; i++)
        {
            int d = Math.Abs(a[i] - b[i]);
            if (d > max) max = d;
        }
        return max;
    }

    public static bool AnyNonZero(byte[] a)
    {
        for (int i = 0; i < a.Length; i++) if (a[i] != 0) return true;
        return false;
    }
}
'@

$asm = [Reflection.Assembly]::LoadFrom($ModAssembly)
$remap = $asm.GetType('TailorMadeWaistlines.GarmentRemap', $true)
$fieldType = $asm.GetType('TailorMadeWaistlines.GarmentRemap+RemapField', $true)
$encodeM = $remap.GetMethod('Encode')
$tryDecodeM = $remap.GetMethod('TryDecode')
$tryLoadM = $remap.GetMethod('TryLoadFromFile')
$tryLoadForProfileM = $remap.GetMethod('TryLoadForProfile')
$facingFromNameM = $remap.GetMethod('FacingFromName')
$warpM = $remap.GetMethod('Warp')

function New-Field([int]$g, [int16]$duQ, [int16]$dvQ, [byte]$flag) {
    $n = $g * $g
    return [Activator]::CreateInstance($fieldType, @(
        $g, 'Male', [byte]2,
        [GarmentRemapTestHelper]::FilledShorts($n, $duQ),
        [GarmentRemapTestHelper]::FilledShorts($n, $dvQ),
        [GarmentRemapTestHelper]::FilledBytes($n, $flag)
    ))
}

# 1. Encode/TryDecode round-trip
$f0 = New-Field 8 256 (-512) 5
[byte[]]$encoded = $encodeM.Invoke($null, @($f0))
$args1 = @($encoded, $null, $null)
$ok = [bool]$tryDecodeM.Invoke($null, $args1)
$decoded = $args1[1]
$err = $args1[2]
Assert-That 'Encode/TryDecode round-trip succeeds' ($ok -and $null -ne $decoded -and $decoded.GridSize -eq 8 -and $decoded.ProfileKey -eq 'Male' -and $decoded.DuQ[0] -eq 256 -and $decoded.DvQ[0] -eq -512) "err=$err"

# 2. Invalid / truncated / bad-magic / missing file fail safely
$badMagic = [byte[]](0, 0, 0, 0, 1, 0, 4, 0, 1, 65, 0)
$argsBad = @($badMagic, $null, $null)
Assert-That 'Bad magic rejected safely' (-not [bool]$tryDecodeM.Invoke($null, $argsBad)) "err=$($argsBad[2])"

$trunc = [byte[]]$encoded[0..($encoded.Length - 2)]
$argsTrunc = @($trunc, $null, $null)
Assert-That 'Truncated payload rejected safely' (-not [bool]$tryDecodeM.Invoke($null, $argsTrunc)) "err=$($argsTrunc[2])"

# Unsupported format version (2), out-of-range gridSize (1), and invalid facing byte (9)
$badVer = [byte[]]$encoded.Clone(); $badVer[4] = 2; $badVer[5] = 0
$argsVer = @($badVer, $null, $null)
Assert-That 'Unsupported version rejected safely' ((-not [bool]$tryDecodeM.Invoke($null, $argsVer)) -and ($argsVer[2] -match 'version')) "err=$($argsVer[2])"

$badGrid = [byte[]]$encoded.Clone(); $badGrid[6] = 1; $badGrid[7] = 0
$argsGrid = @($badGrid, $null, $null)
Assert-That 'Out-of-range gridSize rejected safely' ((-not [bool]$tryDecodeM.Invoke($null, $argsGrid)) -and ($argsGrid[2] -match 'gridSize')) "err=$($argsGrid[2])"

$badFacing = [byte[]]$encoded.Clone(); $badFacing[9 + 4] = 9
$argsFace = @($badFacing, $null, $null)
Assert-That 'Invalid facing byte rejected safely' ((-not [bool]$tryDecodeM.Invoke($null, $argsFace)) -and ($argsFace[2] -match 'facing')) "err=$($argsFace[2])"

[string]$missingFile = [string](Join-Path $ModRoot 'Mod\RemapFields\does_not_exist.vtwr')
$argsMiss = [object[]]@($missingFile, $null)
Assert-That 'Missing file returns false safely' (-not [bool]$tryLoadM.Invoke($null, $argsMiss))

# 3. Identity warp preserves pixels and never mutates input
[byte[]]$src = [GarmentRemapTestHelper]::SolidSquare(32, 32, 8, 6, 24, 26, 200, 120, 60, 255)
[byte[]]$srcCopy = $src.Clone()
$idField = New-Field 8 0 0 4
[byte[]]$warpedId = $warpM.Invoke($null, @($src, 32, 32, $idField))
Assert-That 'Identity warp preserves pixels byte-for-byte' ([GarmentRemapTestHelper]::MaxDiff($src, $warpedId) -eq 0)
Assert-That 'Warp never mutates sourceRgba' ([GarmentRemapTestHelper]::MaxDiff($src, $srcCopy) -eq 0)

# 4. Known translation shifts pixels accurately and preserves transparent cutout (open front)
# Backward map du = -0.25 (=-4096) samples x - 8, shifting the square right by +8 px.
$shiftField = New-Field 8 (-4096) 0 4
[byte[]]$shifted = $warpM.Invoke($null, @($src, 32, 32, $shiftField))
$idxNew = (16 * 32 + 20) * 4
$idxOld = (16 * 32 + 10) * 4
Assert-That 'Known translation shifts opaque region accurately' ($shifted[$idxNew] -eq 200 -and $shifted[$idxNew + 3] -eq 255) "got=$($shifted[$idxNew]),$($shifted[$idxNew+3])"
Assert-That 'Transparent region stays transparent (no invented fabric)' ($shifted[$idxOld + 3] -eq 0) "got alpha=$($shifted[$idxOld+3])"

# 5. Invalid cells (FlagValid = 0) output fully transparent
$invalidField = New-Field 8 0 0 0
[byte[]]$cleared = $warpM.Invoke($null, @($src, 32, 32, $invalidField))
Assert-That 'Invalid grid cells output fully transparent' (-not [GarmentRemapTestHelper]::AnyNonZero($cleared))

# 6. Deterministic output across repeated calls
[byte[]]$shifted2 = $warpM.Invoke($null, @($src, 32, 32, $shiftField))
Assert-That 'Warp is deterministic' ([GarmentRemapTestHelper]::MaxDiff($shifted, $shifted2) -eq 0)

# 6b. FacingFromName & TryLoadForProfile header validation (prevents misplaced .vtwr files)
$fnNorth = [object[]]@('north', [byte]0)
$fnBad = [object[]]@('west', [byte]0)
$okNorth = [bool]$facingFromNameM.Invoke($null, $fnNorth)
$okBad = [bool]$facingFromNameM.Invoke($null, $fnBad)
Assert-That 'FacingFromName maps valid names and rejects unknown' ($okNorth -and $fnNorth[1] -eq 0 -and (-not $okBad))

$tmpProfile = Join-Path ([IO.Path]::GetTempPath()) ("vtw_prof_test_" + [Guid]::NewGuid().ToString('N') + ".vtwr")
try {
    [IO.File]::WriteAllBytes($tmpProfile, $encoded)
    $okMatchArgs = [object[]]@([string]$tmpProfile, 'Male', [byte]2, $null)
    $okMatch = [bool]$tryLoadForProfileM.Invoke($null, $okMatchArgs)
    Assert-That 'TryLoadForProfile accepts matching profile and facing' ($okMatch -and $null -ne $okMatchArgs[3])

    $badProfArgs = [object[]]@([string]$tmpProfile, 'Female', [byte]2, $null)
    $badProf = [bool]$tryLoadForProfileM.Invoke($null, $badProfArgs)
    Assert-That 'TryLoadForProfile rejects mismatched profileKey' ((-not $badProf) -and $null -eq $badProfArgs[3])

    $badFaceArgs = [object[]]@([string]$tmpProfile, 'Male', [byte]0, $null)
    $badFace = [bool]$tryLoadForProfileM.Invoke($null, $badFaceArgs)
    Assert-That 'TryLoadForProfile rejects mismatched facing' ((-not $badFace) -and $null -eq $badFaceArgs[3])
} finally {
    if (Test-Path -LiteralPath $tmpProfile) { Remove-Item -LiteralPath $tmpProfile -Force -ErrorAction SilentlyContinue }
}

# 7. Cross-language Python -> .vtwr -> C# TryLoadFromFile + Warp (synthetic, zero WDI assets)
$exporter = Join-Path $ModRoot 'Art\work\transfer-proto\fable-crack\export_vtwr.py'
$uvCmd = Get-Command uv -ErrorAction SilentlyContinue
if ((Test-Path -LiteralPath $exporter) -and $uvCmd) {
    $tmpVtwr = Join-Path ([IO.Path]::GetTempPath()) ("vtw_cross_test_" + [Guid]::NewGuid().ToString('N') + ".vtwr")
    try {
        & $uvCmd.Source run python $exporter --synthetic shift --profile Male --facing south --grid 16 --out $tmpVtwr | Out-Null
        $pyArgs = [object[]]@([string]$tmpVtwr, $null)
        $pyLoaded = [bool]$tryLoadM.Invoke($null, $pyArgs)
        $pyField = $pyArgs[1]
        Assert-That 'Python-exported .vtwr loads in C# GarmentRemap' ($pyLoaded -and $null -ne $pyField -and $pyField.GridSize -eq 16 -and $pyField.ProfileKey -eq 'Male')
        if ($pyLoaded) {
            # du = -0.125 shifts 32px square right by +4 px (x=8..24 -> x=12..28)
            [byte[]]$pyWarped = $warpM.Invoke($null, @($src, 32, 32, $pyField))
            $idxShiftedIn = (16 * 32 + 25) * 4
            $idxShiftedOut = (16 * 32 + 9) * 4
            Assert-That 'Python->C# warp shifts opaque garment accurately' ($pyWarped[$idxShiftedIn] -eq 200 -and $pyWarped[$idxShiftedIn + 3] -eq 255) "got=$($pyWarped[$idxShiftedIn]),$($pyWarped[$idxShiftedIn+3])"
            Assert-That 'Python->C# warp keeps transparent areas clear' ($pyWarped[$idxShiftedOut + 3] -eq 0) "got alpha=$($pyWarped[$idxShiftedOut+3])"
        }
    } finally {
        if (Test-Path -LiteralPath $tmpVtwr) { Remove-Item -LiteralPath $tmpVtwr -Force -ErrorAction SilentlyContinue }
    }
}

Complete-Tests
