$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = Join-Path $PSScriptRoot '../cat-assets/cats/my-cat'
$output = Join-Path $root 'observation_rest_nod'
[System.IO.Directory]::CreateDirectory($output) | Out-Null
$sheet = [System.Drawing.Bitmap]::new((Join-Path $root 'source/observation_rest_nod-sheet-alpha.png'))
# The paws stay at y=485 in each cell. Use the idle pose scale throughout the nod.
$poses = 0,1,2,3,4,5,5,4,6,7,1,1,7,6,4,5
try {
    for ($i = 0; $i -lt $poses.Count; $i++) {
        $pose = $poses[$i]
        $frame = [System.Drawing.Bitmap]::new(512,512)
        $g = [System.Drawing.Graphics]::FromImage($frame)
        try {
            $g.InterpolationMode = 'HighQualityBicubic'
            $g.PixelOffsetMode = 'HighQuality'
            $region = [System.Drawing.Rectangle]::new(($pose % 4)*384, [Math]::Floor($pose/4)*512,384,512)
            $g.DrawImage($sheet,[System.Drawing.Rectangle]::new(46,0,342,456),$region,[System.Drawing.GraphicsUnit]::Pixel)
            # Discard residual near-transparent background noise from the sheet.
            for ($y = 0; $y -lt 456; $y++) {
                for ($x = 46; $x -lt 388; $x++) {
                    $color = $frame.GetPixel($x,$y)
                    if ($color.A -lt 32) { $frame.SetPixel($x,$y,[System.Drawing.Color]::FromArgb(0)) }
                }
            }
            $frame.Save((Join-Path $output ('frame_{0:000}.png' -f $i)),[System.Drawing.Imaging.ImageFormat]::Png)
        } finally { $g.Dispose(); $frame.Dispose() }
    }
} finally { $sheet.Dispose() }
