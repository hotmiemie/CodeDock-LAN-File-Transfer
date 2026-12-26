# Windows / PowerShell 7. Keep grid edges on physical pixels at each size.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Drawing
$large = @(
'........................'
'........................'
'.....++.................'
'.....++..++.............'
'.........++.............'
'..............##........'
'......#######.##........'
'......#.....#....##.....'
'......#.###.#.##.##.....'
'......#.###.#.##........'
'......#.###.#....##.....'
'......#.....#.#####.....'
'......#######.##........'
'..................####..'
'...###################..'
'...###..##..##..####....'
'....##..##..##..####....'
'.....#############......'
'......###########.......'
'........................'
'....++++..++++..++++....'
'........................'
'........................'
'........................'
)
$compact = @(
'................'
'...+............'
'.....++.........'
'................'
'....#####.##....'
'....#...#.##....'
'....#.#.#...#...'
'....#...#.###...'
'....#####.#.....'
'............###.'
'..############..'
'...##########...'
'....########....'
'................'
'...++..++..++...'
'................'
)
function New-DockIconFrame([int]$Size) {
    $grid = if ($Size -lt 24) { $compact } else { $large }
    $bitmap=[Drawing.Bitmap]::new($Size,$Size)
    $ctx=[Drawing.Graphics]::FromImage($bitmap)
    $ctx.SmoothingMode='AntiAlias'
    $shape=[Drawing.Drawing2D.GraphicsPath]::new()
    $arc=[float]($Size*0.49)
    $offset=[float]($Size-$arc)
    $shape.AddArc(0.0,0.0,$arc,$arc,180,90)
    $shape.AddArc($offset,0.0,$arc,$arc,270,90)
    $shape.AddArc($offset,$offset,$arc,$arc,0,90)
    $shape.AddArc(0.0,$offset,$arc,$arc,90,90)
    $shape.CloseFigure()
    $bg=[Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.Rectangle]::new(0,0,$Size,$Size),
        [Drawing.ColorTranslator]::FromHtml('#287BFB'),
        [Drawing.ColorTranslator]::FromHtml('#193BC8'),69.0)
    $water=[Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#66FFEB'))
    $ctx.FillPath($bg,$shape)
    $ctx.SmoothingMode='None'
    $edge=0..$grid.Count | ForEach-Object { [int][Math]::Round($_*$Size/$grid.Count,[MidpointRounding]::AwayFromZero) }
    for($y=0;$y -lt $grid.Count;$y++){
        if($grid[$y].Length -ne $grid.Count){throw "Grid width: $y"}
        for($x=0;$x -lt $grid.Count;$x++){
            $pixel=$grid[$y][$x]
            if($pixel -eq '.'){continue}
            $pen=if($pixel -eq '+'){$water}else{[Drawing.Brushes]::White}
            $ctx.FillRectangle($pen,$edge[$x],$edge[$y],($edge[$x+1]-$edge[$x]),($edge[$y+1]-$edge[$y]))
        }
    }
    $stream=[IO.MemoryStream]::new()
    $bitmap.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
    $bytes=$stream.ToArray()
    $stream.Dispose()
    $ctx.Dispose()
    $shape.Dispose()
    $water.Dispose()
    $bg.Dispose()
    $bitmap.Dispose()
    return ,$bytes
}
$sizes=16,20,24,32,40,48,64,96,128,256
$frames=foreach($s in $sizes){ ,(New-DockIconFrame $s) }
$writer=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $PSScriptRoot 'CodeDock.ico')))
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$sizes.Count)
    $offset=6+16*$sizes.Count
    for($i=0;$i -lt $sizes.Count;$i++){
        $writer.Write([byte]($sizes[$i]%256))
        $writer.Write([byte]($sizes[$i]%256))
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$frames[$i].Length)
        $writer.Write([int]$offset)
        $offset+=$frames[$i].Length
    }
    foreach($bytes in $frames){ $writer.Write([byte[]]$bytes) }
}finally{ $writer.Dispose() }
[IO.File]::WriteAllBytes((Join-Path $PSScriptRoot 'Dock.png'),(New-DockIconFrame 240))
