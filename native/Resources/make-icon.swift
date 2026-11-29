// Generates the ContainerManager app icon.
//   swift Resources/make-icon.swift Resources
// Writes Resources/AppIcon.icon/Assets/artwork.png (1024 px, full bleed, used by
// actool for the macOS 26 icon), Resources/AppIcon.png (masked preview) and
// Resources/AppIcon.iconset (fallback .icns for older systems).
//
// The mark: two racks of containers with live status lights (running / stopped).
import AppKit

let root = URL(fileURLWithPath: CommandLine.arguments.dropFirst().first ?? "Resources")
let side: CGFloat = 1024
let srgb = CGColorSpace(name: CGColorSpace.sRGB)!

func color(_ hex: UInt32, _ alpha: CGFloat = 1) -> CGColor {
    CGColor(srgbRed: CGFloat(hex >> 16 & 0xff) / 255, green: CGFloat(hex >> 8 & 0xff) / 255,
            blue: CGFloat(hex & 0xff) / 255, alpha: alpha)
}
func mix(_ a: CGColor, _ b: CGColor, _ t: CGFloat) -> CGColor {
    let x = a.components!, y = b.components!
    return CGColor(srgbRed: x[0] + (y[0] - x[0]) * t, green: x[1] + (y[1] - x[1]) * t, blue: x[2] + (y[2] - x[2]) * t, alpha: 1)
}
let white = color(0xFFFFFF), black = color(0x000000)

func gradient(_ ctx: CGContext, _ path: CGPath, _ start: CGColor, _ end: CGColor, from: CGPoint, to: CGPoint) {
    ctx.saveGState(); ctx.addPath(path); ctx.clip()
    let g = CGGradient(colorsSpace: srgb, colors: [start, end] as CFArray, locations: [0, 1])!
    ctx.drawLinearGradient(g, start: from, end: to, options: [.drawsBeforeStartLocation, .drawsAfterEndLocation])
    ctx.restoreGState()
}

func rounded(_ rect: CGRect, _ radius: CGFloat) -> CGPath {
    CGPath(roundedRect: rect, cornerWidth: radius, cornerHeight: radius, transform: nil)
}

/// A recessed rack panel that holds a column of containers.
func panel(_ ctx: CGContext, _ rect: CGRect) {
    let shape = rounded(rect, 64)
    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -18), blur: 40, color: color(0x07090F, 0.60))
    ctx.addPath(shape); ctx.setFillColor(color(0x3A3F4E)); ctx.fillPath()
    ctx.restoreGState()
    gradient(ctx, shape, color(0x474D5E), color(0x2B2F3B), from: CGPoint(x: 0, y: rect.maxY), to: CGPoint(x: 0, y: rect.minY))
    // Bevel: light on the top edge, dark at the bottom.
    ctx.addPath(rounded(rect.insetBy(dx: 1.5, dy: 1.5), 62.5))
    ctx.setStrokeColor(color(0xFFFFFF, 0.10)); ctx.setLineWidth(3); ctx.strokePath()
    ctx.saveGState(); ctx.addPath(shape); ctx.clip()
    let rim = CGGradient(colorsSpace: srgb, colors: [color(0xFFFFFF, 0.16), color(0xFFFFFF, 0)] as CFArray, locations: [0, 1])!
    ctx.drawLinearGradient(rim, start: CGPoint(x: 0, y: rect.maxY), end: CGPoint(x: 0, y: rect.maxY - 70), options: [])
    ctx.restoreGState()
}

/// One container: a convex glass slab with faint corrugation and a status LED.
func slot(_ ctx: CGContext, _ rect: CGRect, running: Bool) {
    let r = rect.height / 2
    let shape = rounded(rect, r)
    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -8), blur: 16, color: color(0x07090F, 0.55))
    ctx.addPath(shape); ctx.setFillColor(color(0xB9BDC8)); ctx.fillPath()
    ctx.restoreGState()
    gradient(ctx, shape, color(0xE4E7EE), color(0xA3A8B6), from: CGPoint(x: 0, y: rect.maxY), to: CGPoint(x: 0, y: rect.minY))

    ctx.saveGState(); ctx.addPath(shape); ctx.clip()
    // Corrugated wall, fading out towards the LED.
    var x = rect.minX + r * 0.9
    let end = rect.maxX - r * 2.2
    while x < end {
        let fade = 1 - (x - rect.minX) / (end - rect.minX) * 0.7
        ctx.setFillColor(color(0xFFFFFF, 0.45 * fade))
        ctx.fill(CGRect(x: x, y: rect.minY + rect.height * 0.24, width: 5, height: rect.height * 0.52))
        ctx.setFillColor(color(0x6E7484, 0.22 * fade))
        ctx.fill(CGRect(x: x + 5, y: rect.minY + rect.height * 0.24, width: 3, height: rect.height * 0.52))
        x += 24
    }
    // Specular band along the top.
    ctx.addPath(rounded(CGRect(x: rect.minX + r * 0.45, y: rect.maxY - rect.height * 0.30, width: rect.width - r * 0.9, height: rect.height * 0.20), rect.height * 0.10))
    ctx.setFillColor(color(0xFFFFFF, 0.45)); ctx.fillPath()
    ctx.restoreGState()
    ctx.addPath(rounded(rect.insetBy(dx: 1.5, dy: 1.5), r - 1.5))
    ctx.setStrokeColor(color(0xFFFFFF, 0.70)); ctx.setLineWidth(3); ctx.strokePath()

    // LED in a small recessed well.
    let d = rect.height * 0.40
    let c = CGPoint(x: rect.maxX - r, y: rect.midY)
    let well = CGRect(x: c.x - d * 0.75, y: c.y - d * 0.75, width: d * 1.5, height: d * 1.5)
    gradient(ctx, CGPath(ellipseIn: well, transform: nil), color(0x80869A), color(0xC9CDD6), from: CGPoint(x: 0, y: well.maxY), to: CGPoint(x: 0, y: well.minY))
    let hue = running ? color(0x33D17A) : color(0xFF4F5A)
    let dot = CGRect(x: c.x - d / 2, y: c.y - d / 2, width: d, height: d)
    ctx.saveGState()
    ctx.setShadow(offset: .zero, blur: 26, color: running ? color(0x33D17A, 0.95) : color(0xFF4F5A, 0.95))
    ctx.setFillColor(hue); ctx.fillEllipse(in: dot)
    ctx.restoreGState()
    let g = CGGradient(colorsSpace: srgb, colors: [mix(hue, white, 0.75), hue, mix(hue, black, 0.35)] as CFArray, locations: [0, 0.5, 1])!
    ctx.saveGState(); ctx.addEllipse(in: dot); ctx.clip()
    ctx.drawRadialGradient(g, startCenter: CGPoint(x: c.x - d * 0.16, y: c.y + d * 0.18), startRadius: 0, endCenter: c, endRadius: d * 0.6, options: [.drawsAfterEndLocation])
    ctx.restoreGState()
    ctx.setFillColor(color(0xFFFFFF, 0.85))
    ctx.fillEllipse(in: CGRect(x: c.x - d * 0.26, y: c.y + d * 0.06, width: d * 0.22, height: d * 0.16))
}

/// Two racks of containers with live status lights: what the app shows at a glance.
func artwork() -> CGImage {
    let ctx = CGContext(data: nil, width: Int(side), height: Int(side), bitsPerComponent: 8, bytesPerRow: 0,
                        space: srgb, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    let full = CGPath(rect: CGRect(x: 0, y: 0, width: side, height: side), transform: nil)
    gradient(ctx, full, color(0x565C6E), color(0x272A35), from: CGPoint(x: 0, y: side), to: CGPoint(x: 0, y: 0))
    let halo = CGGradient(colorsSpace: srgb, colors: [color(0xFFFFFF, 0.16), color(0xFFFFFF, 0)] as CFArray, locations: [0, 1])!
    ctx.drawRadialGradient(halo, startCenter: CGPoint(x: 512, y: 980), startRadius: 0, endCenter: CGPoint(x: 512, y: 980), endRadius: 700, options: [])

    let panelW: CGFloat = 384, panelH: CGFloat = 768, gap: CGFloat = 34
    let left = (side - 2 * panelW - gap) / 2, bottom = (side - panelH) / 2
    let states: [[Bool]] = [[false, true, true, false, true], [true, true, false, true, true]]
    for column in 0..<2 {
        let rect = CGRect(x: left + CGFloat(column) * (panelW + gap), y: bottom, width: panelW, height: panelH)
        panel(ctx, rect)
        let slotH: CGFloat = 108, slotGap: CGFloat = 30, padX: CGFloat = 40
        let top = rect.maxY - (panelH - 5 * slotH - 4 * slotGap) / 2
        for row in 0..<5 {
            let y = top - CGFloat(row + 1) * slotH - CGFloat(row) * slotGap
            slot(ctx, CGRect(x: rect.minX + padX, y: y, width: panelW - 2 * padX, height: slotH), running: states[column][row])
        }
    }
    return ctx.makeImage()!
}

func png(_ image: CGImage, to url: URL, size: Int? = nil, masked: Bool = false) throws {
    let px = size ?? image.width
    let ctx = CGContext(data: nil, width: px, height: px, bitsPerComponent: 8, bytesPerRow: 0,
                        space: srgb, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    ctx.interpolationQuality = .high
    var rect = CGRect(x: 0, y: 0, width: px, height: px)
    if masked {
        // macOS icon grid: 824/1024 body with a continuous-corner squircle and a shadow.
        let inset = CGFloat(px) * 100 / 1024
        rect = rect.insetBy(dx: inset, dy: inset)
        let shape = CGPath(roundedRect: rect, cornerWidth: rect.width * 0.225, cornerHeight: rect.width * 0.225, transform: nil)
        ctx.saveGState()
        ctx.setShadow(offset: CGSize(width: 0, height: -CGFloat(px) * 0.01), blur: CGFloat(px) * 0.02, color: color(0x000000, 0.35))
        ctx.addPath(shape); ctx.setFillColor(color(0x272A35)); ctx.fillPath()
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
