$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
function ColorHex([string]$value) { [Drawing.ColorTranslator]::FromHtml($value) }
function Rounded([single]$x,[single]$y,[single]$w,[single]$h,[single]$r) {
  $p=[Drawing.Drawing2D.GraphicsPath]::new()
  $d=2*$r
  $p.AddArc($x,$y,$d,$d,180,90); $p.AddArc($x+$w-$d,$y,$d,$d,270,90)
  $p.AddArc($x+$w-$d,$y+$h-$d,$d,$d,0,90); $p.AddArc($x,$y+$h-$d,$d,$d,90,90)
  $p.CloseFigure(); return $p
}
function Bar($g,[string]$color,[single]$weight,[single]$left,[single]$right,[single]$y){
  $pen=[Drawing.Pen]::new((ColorHex $color),$weight)
  $pen.StartCap=[Drawing.Drawing2D.LineCap]::Round; $pen.EndCap=$pen.StartCap
  try{$g.DrawLine($pen,$left,$y,$right,$y)}finally{$pen.Dispose()}
}
$sizes=16,24,32,48,64,128,256
$encoded = [System.Collections.Generic.List[byte[]]]::new()
foreach($size in $sizes){
  $bmp=[Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
  $g=[Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode=[Drawing.Drawing2D.SmoothingMode]::AntiAlias
  $g.ScaleTransform($size/256.0,$size/256.0)
  $bg=Rounded 5 5 246 246 61
  $gradient=[Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,256,256),(ColorHex '#311653'),(ColorHex '#0D091B'),50.0)
  $g.FillPath($gradient,$bg)
  $border=[Drawing.Pen]::new((ColorHex '#744AA8'),5)
  $g.DrawPath($border,$bg)
  $glowPath=[Drawing.Drawing2D.GraphicsPath]::new()
  $glowPath.AddEllipse(21,14,218,223)
  $glow=[Drawing.Drawing2D.PathGradientBrush]::new($glowPath)
  $glow.CenterColor=[Drawing.Color]::FromArgb(150,165,91,232)
  $glow.SurroundColors=@([Drawing.Color]::FromArgb(0,48,19,88))
  $g.FillPath($glow,$glowPath)
  Bar $g '#9C7CE8' 12 68 143 82
  Bar $g '#F7EDFF' 18 68 182 127
  Bar $g '#B794F9' 12 68 148 171
  $star=[Drawing.SolidBrush]::new((ColorHex '#FFBEA9'))
  $g.FillEllipse($star,174,68,19,19)
  $ms=[IO.MemoryStream]::new()
  $bmp.Save($ms,[Drawing.Imaging.ImageFormat]::Png)
  $encoded.Add($ms.ToArray())
  $ms.Dispose();$star.Dispose();$glow.Dispose();$glowPath.Dispose();$border.Dispose();$gradient.Dispose();$bg.Dispose();$g.Dispose();$bmp.Dispose()
}
$file=[IO.File]::Create((Join-Path $PSScriptRoot 'Afterglow.ico'))
$writer=[IO.BinaryWriter]::new($file)
try {
  $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]($sizes.Count))
  $offset=6+16*$sizes.Count
  for($i=0;$i -lt $sizes.Count;$i++){
    $s=[byte]($sizes[$i] % 256)
    $writer.Write($s);$writer.Write($s);$writer.Write([byte]0);$writer.Write([byte]0)
    $writer.Write([uint16]1);$writer.Write([uint16]32)
    $writer.Write([uint32]($encoded[$i].Length));$writer.Write([uint32]$offset)
    $offset+=$encoded[$i].Length
  }
  foreach($image in $encoded){$writer.Write($image)}
}finally{$writer.Dispose()}

