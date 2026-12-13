# Writes InstantPose/Resources/Data/LightSetups.json from lighting-setups-map section 5.
# Frame: +Z towards the camera, +X the right of the shot, +Y up, the head at the origin. A spot light shines along its local +Z (test-plan-p6 check 11).
param([Parameter(Mandatory)] [string] $Out)

$ErrorActionPreference = 'Stop'

function Round-Value([double] $v) { [Math]::Round($v, 5) }

# A spot (or point) at $side degrees from the camera axis (positive: the shot's right; 180: straight behind), $up degrees up, $dist metres.
function New-Light([string] $name, [string] $shape, [double] $side, [double] $up, [double] $dist, [double[]] $color, [double] $intensity,
    [double] $range, [int] $flags, [double] $cone = 35, [double] $soft = 6)
{
    $s = $side * [Math]::PI / 180; $u = $up * [Math]::PI / 180
    $p = [Numerics.Vector3]::new([float]($dist * [Math]::Sin($s) * [Math]::Cos($u)), [float]($dist * [Math]::Sin($u)), [float]($dist * [Math]::Cos($s) * [Math]::Cos($u)))
    $q = [Numerics.Quaternion]::Identity
    if ($shape -ne 'PointLight')
    {
        # Aim +Z at the head: yaw about Y, then pitch about X (positive pitch turns +Z down), no roll.
        $d = [Numerics.Vector3]::Normalize([Numerics.Vector3]::Negate($p))
        $yaw = [Math]::Atan2($d.X, $d.Z); $pitch = -[Math]::Asin($d.Y)
        $q = [Numerics.Quaternion]::Normalize([Numerics.Quaternion]::CreateFromYawPitchRoll([float]$yaw, [float]$pitch, 0))
    }
    [ordered]@{
        Version = 1; Name = $name; Anchor = 'None'; Visible = $true; LightShape = $shape; LightFlags = $flags
        Color = @($color | ForEach-Object { Round-Value $_ }); Intensity = $intensity; ShadowPlaneNear = 0.01; ShadowPlaneFar = 17; FalloffType = 1
        FlatLightSkewAngleDegrees = @(0, 0); FalloffFactor = 1; SpotLightAngleDegrees = $cone; AngularFalloffDegrees = $soft; Range = $range
        CharacterShadowRange = 110; Position = @((Round-Value $p.X), (Round-Value $p.Y), (Round-Value $p.Z))
        Rotation = @((Round-Value $q.X), (Round-Value $q.Y), (Round-Value $q.Z), (Round-Value $q.W))
    }
}

# Flags: 1 reflections, 2 dynamic shadows, 4 character shadows. A key casts shadows; front fills don't, so the face keeps one nose shadow.
# Rims and backs cast character shadows only, so they don't shine through the head (round 1: streaks on the nose).
$keyFlags = 7; $fillFlags = 1; $rimFlags = 5
# Intensities: round 1 (house 1250) found keys about 4x too strong at Size 1, so every light is a quarter of its first guess; Clamshell's key
# and fill and High-key's key and fill are 0.18 of it.
$white = 20, 20, 20; $warm = 20, 18.5, 16.5; $cool = 17, 19, 21

function New-Setup([string] $name, [string] $description, [object[]] $lights)
{
    [ordered]@{ Version = 1; Name = $name; Description = $description; Lights = $lights }
}

$setups = @(
    (New-Setup 'Three-point' 'Classic portrait: a key up and to the right, a soft fill on the left and a back light that separates the hair from the background.' @(
        (New-Light 'Key' 'SpotLight' 45 35 2 $warm 0.25 6 $keyFlags)
        (New-Light 'Fill' 'SpotLight' -45 10 2.5 $white 0.0875 6 $fillFlags 45 10)
        (New-Light 'Back' 'SpotLight' -150 45 2 $cool 0.2 5 $rimFlags))),
    (New-Setup 'Rembrandt' 'A key high to the side leaves a small triangle of light on the far cheek. Moody, with a faint fill.' @(
        (New-Light 'Key' 'SpotLight' 45 45 2 $warm 0.25 6 $keyFlags)
        (New-Light 'Fill' 'SpotLight' -45 5 2.5 $white 0.0375 6 $fillFlags 45 10))),
    (New-Setup 'Loop' 'A key a little to the side and up: the nose casts a small loop shadow towards the cheek. Flattering for most faces.' @(
        (New-Light 'Key' 'SpotLight' 30 35 2 $warm 0.25 6 $keyFlags)
        (New-Light 'Fill' 'SpotLight' -30 5 2.5 $white 0.0825 6 $fillFlags 45 10))),
    (New-Setup 'Butterfly' 'A key straight in front and high: a butterfly-shaped shadow under the nose. Glamour lighting that shows the cheekbones.' @(
        (New-Light 'Key' 'SpotLight' 0 50 2 $warm 0.25 6 $keyFlags))),
    (New-Setup 'Clamshell' 'Butterfly with a fill from below: soft, even beauty lighting with few shadows under the eyes and chin.' @(
        (New-Light 'Key' 'SpotLight' 0 45 2 $warm 0.18 6 $keyFlags)
        (New-Light 'Fill' 'SpotLight' 0 -35 1.8 $white 0.09 5 $fillFlags 45 10))),
    (New-Setup 'Split' 'One light from the side, level with the face: half the face lit, half in shadow. Dramatic.' @(
        (New-Light 'Key' 'SpotLight' 90 0 2 $warm 0.25 6 $keyFlags))),
    (New-Setup 'Rim' 'Two lights behind, left and right: an outline of light on the hair and shoulders. Good against a dark background or with a key of your own.' @(
        (New-Light 'Rim left' 'SpotLight' -135 30 2 $cool 0.3 5 $rimFlags)
        (New-Light 'Rim right' 'SpotLight' 135 30 2 $cool 0.3 5 $rimFlags))),
    (New-Setup 'High-key' 'Bright and airy: a key and a nearly equal fill near the camera, and two lights behind that brighten the background.' @(
        (New-Light 'Key' 'SpotLight' 20 15 2.2 $white 0.18 6 $keyFlags 45 10)
        (New-Light 'Fill' 'SpotLight' -20 10 2.2 $white 0.153 6 $fillFlags 45 10)
        (New-Light 'Background left' 'PointLight' -155 10 2.5 $white 0.2 5 $fillFlags)
        (New-Light 'Background right' 'PointLight' 155 10 2.5 $white 0.2 5 $fillFlags))),
    (New-Setup 'Low-key' 'One narrow light from the side and up, the rest in shadow. Use it with Darken surroundings at about 80 %.' @(
        (New-Light 'Key' 'SpotLight' 70 30 2 $warm 0.3 6 $keyFlags 18 4))),
    (New-Setup 'Two-colour' 'Teal from the left and orange from the right, both a little behind the face: a stylised, cinematic look.' @(
        (New-Light 'Teal' 'SpotLight' -100 10 2 @(2, 15, 18) 0.25 6 $rimFlags)
        (New-Light 'Orange' 'SpotLight' 100 10 2 @(20, 9, 2) 0.25 6 $keyFlags)))
)

$json = [ordered]@{ Version = 1; Setups = $setups } | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($Out, $json + "`n", [Text.UTF8Encoding]::new($false))
"Wrote $($setups.Count) setups to $Out"
