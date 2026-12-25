Add-Type -AssemblyName PresentationCore,WindowsBase
function Write-HandCursor($name,$outline,$creases){
 $writer=[IO.BinaryWriter]::new([IO.File]::Create("$PSScriptRoot/src/$name.cur"))
 $writer.Write([byte[]](0,0,2,0,4,0))
 $offset=70
 $images=@()
 $visual=[Windows.Media.DrawingVisual]::new()
 $dc=$visual.RenderOpen()
 $brush=[Windows.Media.BrushConverter]::new()
 $ink=$brush.ConvertFromString('#19243A')
 $pen=[Windows.Media.Pen]::new($ink,1.45)
 $pen.LineJoin='Round'
 $shape=[Windows.Media.Geometry]::Parse($outline)
 $dc.PushTransform([Windows.Media.TranslateTransform]::new(0,1))
 $dc.DrawGeometry($brush.ConvertFromString('#500F172A'),[Windows.Media.Pen]::new($brush.ConvertFromString('#500F172A'),1.8),$shape)
 $dc.Pop()
 $fill=[Windows.Media.LinearGradientBrush]::new([Windows.Media.Colors]::White,[Windows.Media.ColorConverter]::ConvertFromString('#E0E8F7'),90)
 $fill.GradientStops.Insert(1,[Windows.Media.GradientStop]::new([Windows.Media.Colors]::White,0.58))
 $dc.DrawGeometry($fill,$pen,$shape)
 $detail=[Windows.Media.Pen]::new($brush.ConvertFromString('#485574'),1.1)
 $detail.StartLineCap=$detail.EndLineCap='Round'
 $dc.DrawGeometry($null,$detail,[Windows.Media.Geometry]::Parse($creases))
 $dc.Close()
 foreach($size in 32,48,64,96){
  $bmp=[Windows.Media.Imaging.RenderTargetBitmap]::new($size,$size,96*$size/32,96*$size/32,[Windows.Media.PixelFormats]::Pbgra32)
  $bmp.Render($visual)
  $png=[Windows.Media.Imaging.PngBitmapEncoder]::new()
  $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bmp))
  $stream=[IO.MemoryStream]::new()
  $png.Save($stream)
  $images+=,($stream.ToArray())
  $hot=$size/2
  $writer.Write([byte[]]($size,$size,0,0,$hot,0,$hot,0))
  $writer.Write([int]$stream.Length)
  $writer.Write([int]$offset)
  $offset+=$stream.Length
 }
 foreach($bytes in $images){$writer.Write($bytes)}
 $writer.Close()
}
Write-HandCursor Grab 'M11,27 C11,24 8,23 6,20 L3.4,16 C1.5,12.5 5,11.2 7,13.3 L10.3,16.7 L7.5,7.8 C6.6,4.6 10.6,3.5 11.7,6.5 L14,12.7 L13.1,4.8 C12.8,1.4 17.2,1.1 17.5,4.5 L18.1,12.3 L19,6 C19.5,2.7 23.7,3.4 23.3,6.6 L22.3,13.9 L24.1,9.8 C25.4,6.9 29.1,8.3 28.1,11.4 L25.9,18.7 C25.5,22.8 22.7,24 22.7,27 Q22.7,28.5 21.2,28.5 L12.5,28.5 Q11,28.5 11,27Z' 'M14.4,17 L15.3,21 M18.1,16.8 L18.2,21 M22,17.2 L21.3,21'
Write-HandCursor Grabbing 'M10.5,26 C10.4,23.4 6.8,22.8 5,17.6 C4,14.7 5,13.1 7.5,13.6 L7.6,11.8 C7.9,8.9 11.1,8 12.7,9.7 C13.5,6.6 17.5,6.5 18.1,9 C20,6.9 23.3,8.5 23.1,11.2 C25.1,9.9 27.4,11.7 27,14.5 L26.1,19 C25.6,22.4 22.7,23.6 22.7,26 Q22.7,27.5 21.2,27.5 L12,27.5 Q10.5,27.5 10.5,26Z' 'M7.5,13.6 Q10,14 11.7,17 M12.7,9.7 L12.8,14 M18.1,9 L18,13.7 M23.1,11.2 L22.7,15'
