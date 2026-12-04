Add-Type -AssemblyName System.Drawing

function New-MultiSizeIcon {
    param(
        [string]$OutputPath,
        [string]$BgHex,
        [string]$BadgeHex,
        [string]$GlyphType
    )

    $sizes = @(16, 32, 48, 256)
    $pngBlobs = New-Object System.Collections.Generic.List[byte[]]

    foreach ($sz in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap($sz, $sz, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::AntiAliasGridFit
        $g.Clear([System.Drawing.Color]::Transparent)

        $bgColor = [System.Drawing.ColorTranslator]::FromHtml($BgHex)
        $bgBrush = New-Object System.Drawing.SolidBrush($bgColor)
        $pad = [Math]::Max(1, [int]($sz * 0.06))
        $rectSize = $sz - ($pad * 2)
        $g.FillEllipse($bgBrush, $pad, $pad, $rectSize, $rectSize)

        $whitePen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(220, 255, 255, 255), [Math]::Max(1.0, [float]($sz * 0.05)))
        $g.DrawEllipse($whitePen, $pad, $pad, $rectSize, $rectSize)

        $fontSize = [Math]::Max(6.5, [float]($sz * 0.34))
        $font = New-Object System.Drawing.Font("Segoe UI", $fontSize, [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $sf = New-Object System.Drawing.StringFormat
        $sf.Alignment = [System.Drawing.StringAlignment]::Center
        $sf.LineAlignment = [System.Drawing.StringAlignment]::Center
        $textBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
        $label = if ($GlyphType -eq "Server") { "PH" } else { "PH" }
        $g.DrawString($label, $font, $textBrush, (New-Object System.Drawing.RectangleF(0, 0, $sz, $sz)), $sf)

        if ($BadgeHex -ne "") {
            $badgeColor = [System.Drawing.ColorTranslator]::FromHtml($BadgeHex)
            $bSize = [Math]::Max(5, [int]($sz * 0.32))
            $bx = $sz - $bSize - 1
            $by = $sz - $bSize - 1
            $wBrush = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
            $g.FillEllipse($wBrush, $bx - 1, $by - 1, $bSize + 2, $bSize + 2)
            $bBrush = New-Object System.Drawing.SolidBrush($badgeColor)
            $g.FillEllipse($bBrush, $bx, $by, $bSize, $bSize)
            $wBrush.Dispose()
            $bBrush.Dispose()
        }

        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $pngBlobs.Add($ms.ToArray())

        $ms.Dispose()
        $textBrush.Dispose()
        $sf.Dispose()
        $font.Dispose()
        $whitePen.Dispose()
        $bgBrush.Dispose()
        $g.Dispose()
        $bmp.Dispose()
    }

    $fs = [System.IO.File]::Create($OutputPath)
    $bw = New-Object System.IO.BinaryWriter($fs)
    # ICONDIR header
    $bw.Write([uint16]0)
    $bw.Write([uint16]1)
    $bw.Write([uint16]$sizes.Count)

    $offset = 6 + (16 * $sizes.Count)
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $sz = $sizes[$i]
        $blob = $pngBlobs[$i]
        $wByte = if ($sz -ge 256) { [byte]0 } else { [byte]$sz }
        $bw.Write($wByte)
        $bw.Write($wByte)
        $bw.Write([byte]0)
        $bw.Write([byte]0)
        $bw.Write([uint16]1)
        $bw.Write([uint16]32)
        $bw.Write([uint32]$blob.Length)
        $bw.Write([uint32]$offset)
        $offset += $blob.Length
    }
    foreach ($blob in $pngBlobs) {
        $bw.Write($blob)
    }
    $bw.Flush()
    $bw.Dispose()
    $fs.Dispose()
}

$iconsDir = Join-Path $PSScriptRoot "..\assets\icons"
New-Item -ItemType Directory -Force -Path $iconsDir | Out-Null

New-MultiSizeIcon -OutputPath (Join-Path $iconsDir "server.ico")         -BgHex "#17327A" -BadgeHex "#10B981" -GlyphType "Server"
New-MultiSizeIcon -OutputPath (Join-Path $iconsDir "client.ico")         -BgHex "#20409A" -BadgeHex ""        -GlyphType "Client"
New-MultiSizeIcon -OutputPath (Join-Path $iconsDir "tray-connected.ico") -BgHex "#20409A" -BadgeHex "#16A34A" -GlyphType "Client"
New-MultiSizeIcon -OutputPath (Join-Path $iconsDir "tray-warning.ico")   -BgHex "#20409A" -BadgeHex "#F59E0B" -GlyphType "Client"
New-MultiSizeIcon -OutputPath (Join-Path $iconsDir "tray-error.ico")     -BgHex "#20409A" -BadgeHex "#DC2626" -GlyphType "Client"
New-MultiSizeIcon -OutputPath (Join-Path $iconsDir "tray-printing.ico")  -BgHex "#0284C7" -BadgeHex "#38BDF8" -GlyphType "Client"

Write-Host "Generated all 6 multi-resolution .ico files in $iconsDir"
