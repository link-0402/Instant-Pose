# Writes InstantPose/Resources/Data/LightSetups.json from lighting-setups-map section 5 and contact-reach-hints-fixtures-map L3.
# Frame: +Z towards the camera, +X the right of the shot, +Y up, the head at the origin. A spot light shines along its local +Z (test-plan-p6 check 11).
param([Parameter(Mandatory)] [string] $Out)

$ErrorActionPreference = 'Stop'

function Round-Value([double] $v) { [Math]::Round($v, 5) }

# A spot, flat or point light at $side degrees from the camera axis (positive: the shot's right; 180: straight behind), $up degrees up, $dist
# metres. A flat light's skew and scale, and the fixture it was made as, are written only when given.
function New-Light([string] $name, [string] $shape, [double] $side, [double] $up, [double] $dist, [double[]] $color, [double] $intensity,
    [double] $range, [int] $flags, [double] $cone = 35, [double] $soft = 6, [int] $falloff = 1, [object[]] $skew = @(0, 0), [object[]] $scale = $null,
    [string] $fixture = $null)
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
    $light = [ordered]@{
        Version = 1; Name = $name; Anchor = 'None'; Visible = $true; LightShape = $shape; LightFlags = $flags
        Color = @($color | ForEach-Object { Round-Value $_ }); Intensity = (Round-Value $intensity); ShadowPlaneNear = 0.01; ShadowPlaneFar = 17; FalloffType = $falloff
        FlatLightSkewAngleDegrees = @($skew); FalloffFactor = 1; SpotLightAngleDegrees = $cone; AngularFalloffDegrees = $soft; Range = $range
        CharacterShadowRange = 110; Position = @((Round-Value $p.X), (Round-Value $p.Y), (Round-Value $p.Z))
        Rotation = @((Round-Value $q.X), (Round-Value $q.Y), (Round-Value $q.Z), (Round-Value $q.W))
    }
    if ($null -ne $scale -and ($scale[0] -ne 1 -or $scale[1] -ne 1)) { $light.Scale = @($scale) }
    if ($fixture) { $light.Fixture = $fixture }
    $light
}

# Flags: 1 reflections, 2 dynamic shadows, 4 character shadows. A key casts shadows; front fills don't, so the face keeps one nose shadow.
# Rims and backs cast character shadows only, so they don't shine through the head (round 1: streaks on the nose).
$keyFlags = 7; $fillFlags = 1; $rimFlags = 5
# Intensities: round 1 (house 1250) found keys about 4x too strong at Size 1, so every light is a quarter of its first guess; Clamshell's key
# and fill and High-key's key and fill are 0.18 of it.
$white = 20, 20, 20; $warm = 20, 18.5, 16.5; $cool = 17, 19, 21

# The colour at a temperature with the luminance of white 20, as LightKelvin.Color (Tanner Helland's fit, decoded to linear, Rec. 709 luminance).
function Get-Linear([double] $c)
{
    $c = [Math]::Min([Math]::Max($c, 0), 255) / 255
    if ($c -le 0.04045) { $c / 12.92 } else { [Math]::Pow(($c + 0.055) / 1.055, 2.4) }
}
function Get-Kelvin([double] $kelvin)
{
    $t = [Math]::Min([Math]::Max($kelvin, 1900), 10000) / 100
    $r = if ($t -le 66) { 255 } else { 329.698727446 * [Math]::Pow($t - 60, -0.1332047592) }
    $g = if ($t -le 66) { 99.4708025861 * [Math]::Log($t) - 161.1195681661 } else { 288.1221695283 * [Math]::Pow($t - 60, -0.0755148492) }
    $b = if ($t -ge 66) { 255 } elseif ($t -le 19) { 0 } else { 138.5177312231 * [Math]::Log($t - 10) - 305.0447927307 }
    $rgb = @((Get-Linear $r), (Get-Linear $g), (Get-Linear $b))
    $gain = 20 / (0.2126 * $rgb[0] + 0.7152 * $rgb[1] + 0.0722 * $rgb[2])
    @($rgb | ForEach-Object { $_ * $gain })
}

# The intensity that reads as $level of a normal key for a subject $dist away on the falloff type's curve, as LightFixtures.KeyAt: a quarter
# key (0.25) at 2 m on the quadratic curve, brightness falling as d^-(n+1) for type n.
function Get-KeyAt([int] $falloff, [double] $dist, [double] $level = 1)
{
    0.25 * $level * [Math]::Pow($dist / 2, 2) * [Math]::Pow($dist, $falloff - 1)
}

# The fixtures as Game/LightFixtures.cs has them (the offline tests check that every light naming one still matches it): shape, flags, Kelvin
# (null: the shape's white 20), falloff type (0 linear, 1 quadratic, 2 cubic), spot angle, edge softness, range (0: the shape's), skew, scale.
$fixtures = @{
    'Softbox'        = @{ Shape = 'FlatLight'; Flags = 7; Kelvin = $null; Falloff = 1; Cone = 45; Soft = 30; Range = 0; Skew = @(0, 0); Scale = @(1.2, 1.2) }
    'Strip softbox'  = @{ Shape = 'FlatLight'; Flags = 1; Kelvin = $null; Falloff = 1; Cone = 45; Soft = 20; Range = 0; Skew = @(0, 0); Scale = @(0.3, 1.6) }
    'Tube light'     = @{ Shape = 'FlatLight'; Flags = 1; Kelvin = 5600; Falloff = 1; Cone = 45; Soft = 10; Range = 0; Skew = @(0, 0); Scale = @(0.15, 1.2) }
    'Beauty dish'    = @{ Shape = 'SpotLight'; Flags = 7; Kelvin = $null; Falloff = 1; Cone = 50; Soft = 18; Range = 0; Skew = @(0, 0); Scale = @(1, 1) }
    'Hard spot'      = @{ Shape = 'SpotLight'; Flags = 7; Kelvin = $null; Falloff = 1; Cone = 25; Soft = 2; Range = 0; Skew = @(0, 0); Scale = @(1, 1) }
    'Ring light'     = @{ Shape = 'SpotLight'; Flags = 1; Kelvin = $null; Falloff = 1; Cone = 90; Soft = 30; Range = 0; Skew = @(0, 0); Scale = @(1, 1) }
    'Window'         = @{ Shape = 'FlatLight'; Flags = 7; Kelvin = $null; Falloff = 0; Cone = 45; Soft = 5; Range = 5; Skew = @(0.35, 0); Scale = @(1, 1.4) }
    'Practical lamp' = @{ Shape = 'PointLight'; Flags = 1; Kelvin = 2700; Falloff = 2; Cone = 45; Soft = 0.5; Range = 1; Skew = @(0, 0); Scale = @(1, 1) }
    'Bare bulb'      = @{ Shape = 'PointLight'; Flags = 1; Kelvin = $null; Falloff = 1; Cone = 45; Soft = 0.5; Range = 0; Skew = @(0, 0); Scale = @(1, 1) }
    'Candle'         = @{ Shape = 'PointLight'; Flags = 1; Kelvin = 1900; Falloff = 2; Cone = 45; Soft = 0.5; Range = 0.6; Skew = @(0, 0); Scale = @(1, 1) }
}
$shapeRange = @{ SpotLight = 15; FlatLight = 10; PointLight = 8 }

# A light made as $fixture: its fields, its colour unless $color is given, the intensity for $level of a normal key at $dist on its own curve,
# and $range unless 0 (then the fixture's, else the shape's; a flat light's range is its beam's depth).
function New-FixtureLight([string] $fixture, [string] $name, [double] $side, [double] $up, [double] $dist, [double] $level, [double] $range = 0,
    [double[]] $color = $null)
{
    $f = $fixtures[$fixture]
    if ($null -eq $color) { $color = if ($null -ne $f.Kelvin) { Get-Kelvin $f.Kelvin } else { $white } }
    if ($range -le 0) { $range = if ($f.Range -gt 0) { $f.Range } else { $shapeRange[$f.Shape] } }
    New-Light $name $f.Shape $side $up $dist $color (Get-KeyAt $f.Falloff $dist $level) $range $f.Flags $f.Cone $f.Soft -falloff $f.Falloff -skew $f.Skew `
        -scale $f.Scale -fixture $fixture
}

function New-Setup([string] $name, [string] $category, [string] $description, [object[]] $lights)
{
    [ordered]@{ Version = 1; Name = $name; Category = $category; Description = $description; Lights = $lights }
}

$setups = @(
    (New-Setup 'Three-point' 'Portrait' 'Classic portrait: a key up and to the right, a soft fill on the left and a back light that separates the hair from the background.' @(
        (New-Light 'Key' 'SpotLight' 45 35 2 $warm 0.25 6 $keyFlags)
        (New-Light 'Fill' 'SpotLight' -45 10 2.5 $white 0.0875 6 $fillFlags 45 10)
        (New-Light 'Back' 'SpotLight' -150 45 2 $cool 0.2 5 $rimFlags))),
    (New-Setup 'Rembrandt' 'Portrait' 'A key high to the side leaves a small triangle of light on the far cheek. Moody, with a faint fill.' @(
        (New-Light 'Key' 'SpotLight' 45 45 2 $warm 0.25 6 $keyFlags)
        (New-Light 'Fill' 'SpotLight' -45 5 2.5 $white 0.0375 6 $fillFlags 45 10))),
    (New-Setup 'Loop' 'Portrait' 'A key a little to the side and up: the nose casts a small loop shadow towards the cheek. Flattering for most faces.' @(
        (New-Light 'Key' 'SpotLight' 30 35 2 $warm 0.25 6 $keyFlags)
        (New-Light 'Fill' 'SpotLight' -30 5 2.5 $white 0.0825 6 $fillFlags 45 10))),
    (New-Setup 'Butterfly' 'Portrait' 'A key straight in front and high: a butterfly-shaped shadow under the nose. Glamour lighting that shows the cheekbones.' @(
        (New-Light 'Key' 'SpotLight' 0 50 2 $warm 0.25 6 $keyFlags))),
    (New-Setup 'Clamshell' 'Portrait' 'Butterfly with a fill from below: soft, even beauty lighting with few shadows under the eyes and chin.' @(
        (New-Light 'Key' 'SpotLight' 0 45 2 $warm 0.18 6 $keyFlags)
        (New-Light 'Fill' 'SpotLight' 0 -35 1.8 $white 0.09 5 $fillFlags 45 10))),
    (New-Setup 'Split' 'Portrait' 'One light from the side, level with the face: half the face lit, half in shadow. Dramatic.' @(
        (New-Light 'Key' 'SpotLight' 90 0 2 $warm 0.25 6 $keyFlags))),
    (New-Setup 'Rim' 'Portrait' 'Two lights behind, left and right: an outline of light on the hair and shoulders. Good against a dark background or with a key of your own.' @(
        (New-Light 'Rim left' 'SpotLight' -135 30 2 $cool 0.3 5 $rimFlags)
        (New-Light 'Rim right' 'SpotLight' 135 30 2 $cool 0.3 5 $rimFlags))),
    (New-Setup 'High-key' 'Portrait' 'Bright and airy: a key and a nearly equal fill near the camera, and two lights behind that brighten the background.' @(
        (New-Light 'Key' 'SpotLight' 20 15 2.2 $white 0.18 6 $keyFlags 45 10)
        (New-Light 'Fill' 'SpotLight' -20 10 2.2 $white 0.153 6 $fillFlags 45 10)
        (New-Light 'Background left' 'PointLight' -155 10 2.5 $white 0.2 5 $fillFlags)
        (New-Light 'Background right' 'PointLight' 155 10 2.5 $white 0.2 5 $fillFlags))),
    (New-Setup 'Low-key' 'Portrait' 'One narrow light from the side and up, the rest in shadow. Use it with Darken surroundings at about 80 %.' @(
        (New-Light 'Key' 'SpotLight' 70 30 2 $warm 0.3 6 $keyFlags 18 4))),
    (New-Setup 'Two-colour' 'Cinematic' 'Teal from the left and orange from the right, one on each cheek: a stylised, cinematic look.' @(
        (New-Light 'Teal' 'SpotLight' -75 10 2 @(2, 15, 18) 0.25 6 $rimFlags)
        (New-Light 'Orange' 'SpotLight' 75 10 2 @(20, 9, 2) 0.25 6 $keyFlags))),

    # contact-reach-hints-fixtures-map L3: lights made as the L1 fixtures where one fits, intensities by Get-KeyAt from each light's distance and
    # falloff (a key at level 1, fills and rims scaled down from it), all to be tuned by eye in game. A rim or back light needs character
    # shadows (flags 5), which no fixture has, so those stay plain lights. Static: no flicker or other animation.
    (New-Setup 'Soft clamshell' 'Portrait' 'A beauty dish high in front and a soft fill from below: even, glowing beauty light with crisp catchlights and few shadows under the eyes.' @(
        (New-FixtureLight 'Beauty dish' 'Key' 0 40 1.8 0.72 6)
        (New-Light 'Fill' 'SpotLight' 0 -30 1.6 $white (Get-KeyAt 1 1.6 0.36) 5 $fillFlags 60 20))),
    (New-Setup 'Hard split' 'Portrait' 'A hard spot from the side lights half the face with a sharp edge; a faint kicker behind the other side keeps the dark half off the background.' @(
        (New-FixtureLight 'Hard spot' 'Key' 90 5 2 1 6)
        (New-Light 'Kicker' 'SpotLight' -135 20 2 $cool (Get-KeyAt 1 2 0.6) 5 $rimFlags))),
    (New-Setup 'Broad' 'Portrait' 'Turn the face a little to the left of the shot: a softbox on the right lights the cheek nearer the camera, which widens the face.' @(
        (New-FixtureLight 'Softbox' 'Key' 50 30 2 1 6)
        (New-Light 'Fill' 'SpotLight' -40 5 2.5 $white (Get-KeyAt 1 2.5 0.3) 6 $fillFlags 45 10))),
    (New-Setup 'Short' 'Portrait' 'Turn the face a little to the left of the shot, towards a softbox there: it lights the far cheek and leaves the near one in shadow, which slims the face.' @(
        (New-FixtureLight 'Softbox' 'Key' -55 30 2 1 6)
        (New-Light 'Fill' 'SpotLight' 35 5 2.5 $white (Get-KeyAt 1 2.5 0.25) 6 $fillFlags 45 10))),
    (New-Setup 'Softbox high-key' 'Portrait' 'Bright and airy with soft edges: a softbox key, a strip softbox fill nearly as strong, and two bare bulbs behind that brighten the background.' @(
        (New-FixtureLight 'Softbox' 'Key' 25 20 2.2 0.72 6)
        (New-FixtureLight 'Strip softbox' 'Fill' -25 10 2.2 0.6 6)
        (New-FixtureLight 'Bare bulb' 'Background left' -155 10 2.5 0.8 5)
        (New-FixtureLight 'Bare bulb' 'Background right' 155 10 2.5 0.8 5))),
    (New-Setup 'Spot low-key' 'Portrait' 'A hard spot high to the side and a faint cool rim behind, the rest in shadow. Use it with Darken surroundings at about 80 %.' @(
        (New-FixtureLight 'Hard spot' 'Key' 65 35 2 1 6)
        (New-Light 'Rim' 'SpotLight' -140 25 2 $cool (Get-KeyAt 1 2 0.5) 5 $rimFlags))),
    (New-Setup 'Strip rim' 'Portrait' 'Two tall strips behind, left and right: thin lines of light down the hair, cheeks and shoulders. Add a key of your own, or keep it as a silhouette.' @(
        (New-Light 'Strip left' 'FlatLight' -140 20 2 $cool (Get-KeyAt 1 2 1.2) 6 $rimFlags 45 20 -scale @(0.3, 1.6))
        (New-Light 'Strip right' 'FlatLight' 140 20 2 $cool (Get-KeyAt 1 2 1.2) 6 $rimFlags 45 20 -scale @(0.3, 1.6)))),
    (New-Setup 'Beauty ring' 'Portrait' 'A ring light around the lens: flat, shadowless light with round catchlights in the eyes, and a soft light on the hair from behind.' @(
        (New-FixtureLight 'Ring light' 'Ring' 0 3 1.5 0.8 5)
        (New-Light 'Hair' 'SpotLight' 180 50 2 $warm (Get-KeyAt 1 2 0.6) 5 $rimFlags))),
    (New-Setup 'Noir window' 'Cinematic' 'Hard daylight slanting in through a window from the side, the rest dark. For blinds, give the window light a slatted texture, and use Darken surroundings.' @(
        (New-FixtureLight 'Window' 'Window' 70 30 2.5 1))),
    (New-Setup 'Two-tone neon' 'Cinematic' 'Two neon tubes close in, pink on the left and cyan on the right: saturated colour on each side of the face, as under a city sign.' @(
        (New-FixtureLight 'Tube light' 'Pink' -80 5 1.5 1 5 @(20, 4, 16))
        (New-FixtureLight 'Tube light' 'Cyan' 80 5 1.5 1 5 @(3, 16, 20)))),
    (New-Setup 'Moonlight' 'Cinematic' 'A cool, hard light from high up on the left with a faint blue fill: night outdoors. Pair it with a night sky or Darken surroundings.' @(
        (New-FixtureLight 'Hard spot' 'Key' -50 55 2.5 0.6 6 (Get-Kelvin 9000))
        (New-Light 'Fill' 'SpotLight' 30 0 2.5 (Get-Kelvin 10000) (Get-KeyAt 1 2.5 0.15) 6 $fillFlags 45 10))),
    (New-Setup 'Sunset' 'Cinematic' 'A low, deep orange sun from the right, a glow from behind on the same side and a cool sky fill on the left: golden hour.' @(
        (New-FixtureLight 'Hard spot' 'Key' 70 8 2.5 1 6 (Get-Kelvin 2200))
        (New-Light 'Back glow' 'SpotLight' 150 15 2 (Get-Kelvin 2200) (Get-KeyAt 1 2 0.6) 5 $rimFlags)
        (New-Light 'Fill' 'SpotLight' -40 25 2.5 (Get-Kelvin 9000) (Get-KeyAt 1 2.5 0.3) 6 $fillFlags 45 10))),
    (New-Setup 'Overhead interrogation' 'Cinematic' 'One hard light straight above the head: deep shadows in the eyes and under the nose and chin, and a faint bounce from the table below.' @(
        (New-FixtureLight 'Hard spot' 'Key' 0 80 1.5 1 5 (Get-Kelvin 3500))
        (New-Light 'Bounce' 'SpotLight' 0 -40 1.2 (Get-Kelvin 3500) (Get-KeyAt 1 1.2 0.12) 4 $fillFlags 60 20))),
    (New-Setup 'Under-light' 'Cinematic' 'A hard light from below and in front throws shadows up the face: the campfire-story, horror look. A dim rim behind keeps the head off the background.' @(
        # -35 degrees at 1.2 m keeps it about 0.7 m under the head, above the floor for short races and seated poses.
        (New-FixtureLight 'Hard spot' 'Key' 0 -35 1.2 0.8 5)
        (New-Light 'Rim' 'SpotLight' 180 30 2 $cool (Get-KeyAt 1 2 0.4) 5 $rimFlags))),
    (New-Setup 'Candlelit table' 'Scene' 'Two candles on a table in front, below the face, and a dim warm glow of the room from the left. Static flames: no flicker.' @(
        (New-FixtureLight 'Candle' 'Candle right' 15 -35 0.5 0.8 1.2)
        (New-FixtureLight 'Candle' 'Candle left' -25 -30 0.6 0.6 1.2)
        (New-Light 'Room' 'SpotLight' -40 10 2.5 (Get-Kelvin 2700) (Get-KeyAt 1 2.5 0.1) 6 $fillFlags 60 20))),
    (New-Setup 'Desk lamp' 'Scene' 'A warm lamp on the desk to the right, just below the face, and a faint cool fill from the left as from a window at night.' @(
        (New-FixtureLight 'Practical lamp' 'Lamp' 50 -10 0.8 1 1.8)
        (New-Light 'Fill' 'SpotLight' -45 10 2.5 (Get-Kelvin 7000) (Get-KeyAt 1 2.5 0.15) 6 $fillFlags 45 10))),
    (New-Setup 'Fireside' 'Scene' 'The warm glow of a fire low to the right, embers lower and nearer, and a cool rim from behind on the left as from a window. Static: no flicker.' @(
        (New-FixtureLight 'Bare bulb' 'Fire' 70 -30 1.2 1 4 (Get-Kelvin 1900))
        (New-FixtureLight 'Bare bulb' 'Embers' 40 -50 0.9 0.4 3 (Get-Kelvin 1900))
        (New-Light 'Rim' 'SpotLight' -140 30 2 (Get-Kelvin 8000) (Get-KeyAt 1 2 0.3) 5 $rimFlags))),
    (New-Setup 'TV glow' 'Scene' 'A screen in front and a little below lights the face a cool blue, with a warm lamp behind on the left: late night on the sofa.' @(
        (New-FixtureLight 'Softbox' 'Screen' 0 -10 1.8 0.6 6 (Get-Kelvin 9000))
        (New-Light 'Lamp behind' 'SpotLight' -130 20 2 (Get-Kelvin 2700) (Get-KeyAt 1 2 0.3) 5 $rimFlags))),
    (New-Setup 'Street lamp' 'Scene' 'An orange sodium lamp high above and to the right, a little way off, with a faint blue night fill from the left.' @(
        (New-FixtureLight 'Hard spot' 'Lamp' 35 60 3 1 8 (Get-Kelvin 2200))
        (New-Light 'Fill' 'SpotLight' -40 10 3 (Get-Kelvin 9000) (Get-KeyAt 1 3 0.15) 8 $fillFlags 45 10))),
    (New-Setup 'Stage spot' 'Scene' 'A follow spot from far in front and above, with magenta and blue washes behind on each side. Use it with Darken surroundings.' @(
        (New-FixtureLight 'Hard spot' 'Follow spot' 10 35 4 1 10)
        (New-Light 'Wash left' 'SpotLight' -150 40 2.5 @(16, 3, 18) (Get-KeyAt 1 2.5 0.8) 6 $rimFlags)
        (New-Light 'Wash right' 'SpotLight' 150 40 2.5 @(3, 8, 20) (Get-KeyAt 1 2.5 0.8) 6 $rimFlags)))
)

$json = [ordered]@{ Version = 1; Setups = $setups } | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($Out, $json + "`n", [Text.UTF8Encoding]::new($false))
"Wrote $($setups.Count) setups to $Out"
