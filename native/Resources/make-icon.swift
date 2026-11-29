// Generates the ContainerManager app icon.
//   swift Resources/make-icon.swift
// Writes Resources/AppIcon.icon/Assets/artwork.png (1024 px, full bleed, used by
// actool for the macOS 26 icon), Resources/AppIcon.png (masked preview) and
// Resources/AppIcon.iconset (fallback .icns for older systems).
import AppKit

let root = URL(fileURLWithPath: CommandLine.arguments.dropFirst().first ?? "Resources")
let side: CGFloat = 1024

func color(_ hex: UInt32, _ alpha: CGFloat = 1) -> CGColor {
    CGColor(srgbRed: CGFloat(hex >> 16 & 0xff) / 255, green: CGFloat(hex >> 8 & 0xff) / 255,
            blue: CGFloat(hex & 0xff) / 255, alpha: alpha)
}
func mix(_ a: CGColor, _ b: CGColor, _ t: CGFloat) -> CGColor {
    let x = a.components!, y = b.components!
    return CGColor(srgbRed: x[0] + (y[0] - x[0]) * t, green: x[1] + (y[1] - x[1]) * t, blue: x[2] + (y[2] - x[2]) * t, alpha: 1)
}
let white = color(0xFFFFFF), black = color(0x000000)

func gradient(_ ctx: CGContext, _ path: CGPath, _ top: CGColor, _ bottom: CGColor, from: CGPoint, to: CGPoint) {
    ctx.saveGState(); ctx.addPath(path); ctx.clip()
    let g = CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB), colors: [top, bottom] as CFArray, locations: [0, 1])!
    ctx.drawLinearGradient(g, start: from, end: to, options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
    ctx.restoreGState()
}

/// A shipping container in cabinet projection: front face, top face and right side.
func container(_ ctx: CGContext, x: CGFloat, y: CGFloat, w: CGFloat, h: CGFloat, depth d: CGFloat, base: UInt32) {
    let c = color(base)
    let dx = d, dy = d * 0.62
    let front = CGPath(roundedRect: CGRect(x: x, y: y, width: w, height: h), cornerWidth: 10, cornerHeight: 10, transform: nil)
    let top = CGMutablePath()
    top.move(to: CGPoint(x: x + 4, y: y + h)); top.addLine(to: CGPoint(x: x + dx + 4, y: y + h + dy))
    top.addLine(to: CGPoint(x: x + w + dx - 2, y: y + h + dy)); top.addLine(to: CGPoint(x: x + w - 2, y: y + h)); top.closeSubpath()
    let right = CGMutablePath()
    right.move(to: CGPoint(x: x + w - 2, y: y + 4)); right.addLine(to: CGPoint(x: x + w + dx - 2, y: y + dy + 4))
    right.addLine(to: CGPoint(x: x + w + dx - 2, y: y + h + dy)); right.addLine(to: CGPoint(x: x + w - 2, y: y + h)); right.closeSubpath()

    // Soft shadow under the whole block.
    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -18), blur: 38, color: color(0x000000, 0.55))
    ctx.addPath(front); ctx.addPath(right); ctx.setFillColor(c); ctx.fillPath()
    ctx.restoreGState()

    gradient(ctx, top, mix(c, white, 0.55), mix(c, white, 0.30), from: CGPoint(x: x, y: y + h + dy), to: CGPoint(x: x, y: y + h))
    gradient(ctx, right, mix(c, black, 0.38), mix(c, black, 0.55), from: CGPoint(x: x + w, y: y + h), to: CGPoint(x: x + w + dx, y: y))
    gradient(ctx, front, mix(c, white, 0.12), mix(c, black, 0.18), from: CGPoint(x: x, y: y + h), to: CGPoint(x: x, y: y))

    // Corrugated walls: alternating light and dark ribs.
    ctx.saveGState(); ctx.addPath(front); ctx.clip()
    let rib: CGFloat = 26, door = w * 0.30
    var rx = x + 18
    while rx < x + w - door - 10 {
        ctx.setFillColor(mix(c, white, 0.22)); ctx.fill(CGRect(x: rx, y: y + 16, width: 7, height: h - 32))
        ctx.setFillColor(mix(c, black, 0.28)); ctx.fill(CGRect(x: rx + 8, y: y + 16, width: 4, height: h - 32))
        rx += rib
    }
    // Door end with two lock bars and handles.
    let doorX = x + w - door
    ctx.setFillColor(mix(c, black, 0.30)); ctx.fill(CGRect(x: doorX - 3, y: y + 10, width: 5, height: h - 20))
    for bar in [doorX + door * 0.33, doorX + door * 0.68] {
        ctx.setFillColor(mix(c, white, 0.70)); ctx.fill(CGRect(x: bar, y: y + 14, width: 8, height: h - 28))
        ctx.setFillColor(mix(c, white, 0.85))
        ctx.addPath(CGPath(roundedRect: CGRect(x: bar - 7, y: y + h * 0.44, width: 22, height: 12), cornerWidth: 4, cornerHeight: 4, transform: nil))
        ctx.fillPath()
    }
    // Top and bottom rails.
    ctx.setFillColor(mix(c, white, 0.30)); ctx.fill(CGRect(x: x, y: y + h - 12, width: w, height: 12))
    ctx.setFillColor(mix(c, black, 0.35)); ctx.fill(CGRect(x: x, y: y, width: w, height: 12))
    ctx.restoreGState()

    // Crisp edge highlight.
    ctx.addPath(front); ctx.setStrokeColor(mix(c, white, 0.45)); ctx.setLineWidth(2.5); ctx.strokePath()
}

func artwork() -> CGImage {
    let ctx = CGContext(data: nil, width: Int(side), height: Int(side), bitsPerComponent: 8, bytesPerRow: 0,
                        space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    // Background: deep navy with a teal glow, matching the family of apps.
    ctx.setFillColor(color(0x0B1230)); ctx.fill(CGRect(x: 0, y: 0, width: side, height: side))
    let glow = CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB),
                          colors: [color(0x1F4FA8, 0.95), color(0x15306E, 0.6), color(0x0B1230, 0)] as CFArray, locations: [0, 0.45, 1])!
    ctx.drawRadialGradient(glow, startCenter: CGPoint(x: 512, y: 560), startRadius: 0, endCenter: CGPoint(x: 512, y: 560), endRadius: 760, options: [])
    // Faint grid floor that recedes, hinting at a dock or a cluster.
    ctx.saveGState()
    ctx.setStrokeColor(color(0x5EF2C6, 0.10)); ctx.setLineWidth(2)
    for i in stride(from: -6, through: 6, by: 1) {
        ctx.move(to: CGPoint(x: 512 + CGFloat(i) * 40, y: 250)); ctx.addLine(to: CGPoint(x: 512 + CGFloat(i) * 150, y: 0))
    }
    for (row, yy) in [228.0, 185, 128, 55].enumerated() {
        ctx.setStrokeColor(color(0x5EF2C6, 0.12 - CGFloat(row) * 0.02))
        ctx.move(to: CGPoint(x: 0, y: yy)); ctx.addLine(to: CGPoint(x: side, y: yy))
    }
    ctx.strokePath()
    ctx.restoreGState()

    let w: CGFloat = 362, h: CGFloat = 190, d: CGFloat = 64, gap: CGFloat = 22
    let total = 2 * w + gap + d
    let left = (side - total) / 2, bottom: CGFloat = 238
    container(ctx, x: left, y: bottom, w: w, h: h, depth: d, base: 0x2F8BFF)          // blue
    container(ctx, x: left + w + gap, y: bottom, w: w, h: h, depth: d, base: 0xFF7A59) // coral
    container(ctx, x: left + (w + gap) / 2, y: bottom + h + 18, w: w, h: h, depth: d, base: 0x2FD9A7) // mint
    return ctx.makeImage()!
}

func png(_ image: CGImage, to url: URL, size: Int? = nil, masked: Bool = false) throws {
    let px = size ?? image.width
    let ctx = CGContext(data: nil, width: px, height: px, bitsPerComponent: 8, bytesPerRow: 0,
                        space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    ctx.interpolationQuality = .high
    var rect = CGRect(x: 0, y: 0, width: px, height: px)
    if masked {
        // macOS icon grid: 824/1024 body with a continuous-corner squircle and a shadow.
        let inset = CGFloat(px) * 100 / 1024
        rect = rect.insetBy(dx: inset, dy: inset)
        let shape = CGPath(roundedRect: rect, cornerWidth: rect.width * 0.225, cornerHeight: rect.width * 0.225, transform: nil)
        ctx.saveGState()
        ctx.setShadow(offset: CGSize(width: 0, height: -CGFloat(px) * 0.01), blur: CGFloat(px) * 0.02, color: color(0x000000, 0.35))
        ctx.addPath(shape); ctx.setFillColor(color(0x0B1230)); ctx.fillPath()
        ctx.restoreGState()
        ctx.addPath(shape); ctx.clip()
    }
    ctx.draw(image, in: rect)
    let rep = NSBitmapImageRep(cgImage: ctx.makeImage()!)
    try rep.representation(using: .png, properties: [:])!.write(to: url)
}

let art = artwork()
let fm = FileManager.default
let assets = root.appendingPathComponent("AppIcon.icon/Assets")
try fm.createDirectory(at: assets, withIntermediateDirectories: true)
try png(art, to: assets.appendingPathComponent("artwork.png"))
try png(art, to: root.appendingPathComponent("AppIcon.png"), masked: true)
let iconset = root.appendingPathComponent("AppIcon.iconset")
try? fm.removeItem(at: iconset)
try fm.createDirectory(at: iconset, withIntermediateDirectories: true)
for base in [16, 32, 128, 256, 512] {
    try png(art, to: iconset.appendingPathComponent("icon_\(base)x\(base).png"), size: base, masked: true)
    try png(art, to: iconset.appendingPathComponent("icon_\(base)x\(base)@2x.png"), size: base * 2, masked: true)
}
print("Icon written to", root.path)
