// Generates the ContainerManager app icon.
//   swift Resources/make-icon.swift Resources
// Writes Resources/AppIcon.icon/Assets/artwork.png (1024 px, full bleed, used by
// actool for the macOS 26 icon), Resources/AppIcon.png (masked preview) and
// Resources/AppIcon.iconset (fallback .icns for older systems).
//
// The mark: a large isometric glass container holding smaller solid containers,
// i.e. isolated workloads packed and managed together.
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

typealias P3 = (CGFloat, CGFloat, CGFloat)

/// Isometric space: x runs to the lower right, y to the lower left, z up.
/// One unit is the edge of the outer container.
struct Iso {
    let center: CGPoint, scale: CGFloat
    func p(_ x: CGFloat, _ y: CGFloat, _ z: CGFloat) -> CGPoint {
        CGPoint(x: center.x + (x - y) * 0.866 * scale, y: center.y + (z - 0.5) * scale - (x + y - 1) * 0.5 * scale)
    }
    func p(_ v: P3) -> CGPoint { p(v.0, v.1, v.2) }
    func quad(_ a: P3, _ b: P3, _ c: P3, _ d: P3) -> CGPath {
        let path = CGMutablePath()
        path.addLines(between: [p(a), p(b), p(c), p(d)])
        path.closeSubpath()
        return path
    }
}

/// A solid inner container: lid, left wall (y = max) and right wall (x = max).
func solidBox(_ ctx: CGContext, _ iso: Iso, x: CGFloat, y: CGFloat, z: CGFloat, size s: CGFloat, base: UInt32) {
    let c = color(base)
    let top = iso.quad((x, y, z + s), (x + s, y, z + s), (x + s, y + s, z + s), (x, y + s, z + s))
    let left = iso.quad((x, y + s, z), (x + s, y + s, z), (x + s, y + s, z + s), (x, y + s, z + s))
    let right = iso.quad((x + s, y, z), (x + s, y + s, z), (x + s, y + s, z + s), (x + s, y, z + s))
    ctx.saveGState()
    ctx.setShadow(offset: CGSize(width: 0, height: -10), blur: 26, color: color(0x050A24, 0.55))
    ctx.addPath(left); ctx.addPath(right); ctx.setFillColor(c); ctx.fillPath()
    ctx.restoreGState()
    gradient(ctx, top, mix(c, white, 0.55), mix(c, white, 0.30), from: iso.p(x, y, z + s), to: iso.p(x + s, y + s, z + s))
    gradient(ctx, left, mix(c, white, 0.08), mix(c, black, 0.12), from: iso.p(x, y + s, z + s), to: iso.p(x, y + s, z))
    gradient(ctx, right, mix(c, black, 0.22), mix(c, black, 0.40), from: iso.p(x + s, y, z + s), to: iso.p(x + s, y, z))
    // Corrugation on both visible walls.
    ctx.setLineCap(.round); ctx.setLineWidth(4)
    for i in 1..<6 {
        let t = CGFloat(i) / 6
        ctx.setStrokeColor(mix(c, white, 0.30))
        ctx.move(to: iso.p(x + s * t, y + s, z + s * 0.14)); ctx.addLine(to: iso.p(x + s * t, y + s, z + s * 0.86)); ctx.strokePath()
        ctx.setStrokeColor(mix(c, black, 0.45))
        ctx.move(to: iso.p(x + s, y + s * t, z + s * 0.14)); ctx.addLine(to: iso.p(x + s, y + s * t, z + s * 0.86)); ctx.strokePath()
    }
    // Lit edges.
    ctx.setLineJoin(.round); ctx.setLineWidth(3.5); ctx.setStrokeColor(mix(c, white, 0.65))
    ctx.addPath(top); ctx.strokePath()
    ctx.move(to: iso.p(x + s, y + s, z)); ctx.addLine(to: iso.p(x + s, y + s, z + s)); ctx.strokePath()
}

func artwork() -> CGImage {
    let ctx = CGContext(data: nil, width: Int(side), height: Int(side), bitsPerComponent: 8, bytesPerRow: 0,
                        space: srgb, bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue)!
    // Background: luminous blue at the top, deep indigo at the bottom.
    let full = CGPath(rect: CGRect(x: 0, y: 0, width: side, height: side), transform: nil)
    gradient(ctx, full, color(0x4C86F5), color(0x12194A), from: CGPoint(x: 0, y: side), to: CGPoint(x: 0, y: 0))
    let halo = CGGradient(colorsSpace: srgb, colors: [color(0x9FD4FF, 0.35), color(0x9FD4FF, 0)] as CFArray, locations: [0, 1])!
    ctx.drawRadialGradient(halo, startCenter: CGPoint(x: 512, y: 600), startRadius: 0, endCenter: CGPoint(x: 512, y: 600), endRadius: 520, options: [])

    let iso = Iso(center: CGPoint(x: 512, y: 520), scale: 352)
    // Floor shadow.
    let floor = CGGradient(colorsSpace: srgb, colors: [color(0x050A24, 0.55), color(0x050A24, 0)] as CFArray, locations: [0, 1])!
    ctx.saveGState()
    ctx.translateBy(x: 512, y: iso.p(1, 1, 0).y - 6); ctx.scaleBy(x: 1, y: 0.32)
    ctx.drawRadialGradient(floor, startCenter: .zero, startRadius: 0, endCenter: .zero, endRadius: 400, options: [])
    ctx.restoreGState()

    // Back walls and floor of the glass container, seen through the front.
    let floorFace = iso.quad((0, 0, 0), (1, 0, 0), (1, 1, 0), (0, 1, 0))
    let backLeft = iso.quad((0, 0, 0), (0, 1, 0), (0, 1, 1), (0, 0, 1))
    let backRight = iso.quad((0, 0, 0), (1, 0, 0), (1, 0, 1), (0, 0, 1))
    for (face, alpha) in [(backLeft, 0.10), (backRight, 0.14), (floorFace, 0.20)] {
        ctx.addPath(face); ctx.setFillColor(color(0xCFE6FF, CGFloat(alpha))); ctx.fillPath()
    }
    ctx.setLineWidth(3); ctx.setLineJoin(.round); ctx.setStrokeColor(color(0xFFFFFF, 0.28))
    let hidden: [(P3, P3)] = [((0, 0, 0), (0, 0, 1)), ((0, 0, 0), (1, 0, 0)), ((0, 0, 0), (0, 1, 0))]
    for (a, b) in hidden { ctx.move(to: iso.p(a)); ctx.addLine(to: iso.p(b)) }
    ctx.strokePath()

    // Workloads packed inside, drawn back to front.
    let s: CGFloat = 0.40
    solidBox(ctx, iso, x: 0.54, y: 0.08, z: 0.0, size: s, base: 0x2F8BFF)   // right
    solidBox(ctx, iso, x: 0.08, y: 0.54, z: 0.0, size: s, base: 0xFF7A59)   // left
    solidBox(ctx, iso, x: 0.31, y: 0.31, z: s, size: s, base: 0x2FD9A7)     // stacked on top

    // Front walls and lid: frosted glass with ribs, so the cargo stays visible.
    let frontLeft = iso.quad((0, 1, 0), (1, 1, 0), (1, 1, 1), (0, 1, 1))
    let frontRight = iso.quad((1, 0, 0), (1, 1, 0), (1, 1, 1), (1, 0, 1))
    let lid = iso.quad((0, 0, 1), (1, 0, 1), (1, 1, 1), (0, 1, 1))
    gradient(ctx, frontLeft, color(0xFFFFFF, 0.24), color(0xBFDBFF, 0.08), from: iso.p(0, 1, 1), to: iso.p(1, 1, 0))
    gradient(ctx, frontRight, color(0xFFFFFF, 0.16), color(0x9CC4FF, 0.05), from: iso.p(1, 0, 1), to: iso.p(1, 1, 0))
    gradient(ctx, lid, color(0xFFFFFF, 0.30), color(0xFFFFFF, 0.12), from: iso.p(0, 0, 1), to: iso.p(1, 1, 1))
    ctx.setLineCap(.round); ctx.setLineWidth(5); ctx.setStrokeColor(color(0xFFFFFF, 0.16))
    for i in 1..<10 {
        let t = CGFloat(i) / 10
        ctx.move(to: iso.p(t, 1, 0.06)); ctx.addLine(to: iso.p(t, 1, 0.94)); ctx.strokePath()
        ctx.move(to: iso.p(1, t, 0.06)); ctx.addLine(to: iso.p(1, t, 0.94)); ctx.strokePath()
    }
    // Glass sheen across the left wall.
    let sheen = iso.quad((0.05, 1, 0.62), (0.42, 1, 0.98), (0.56, 1, 0.98), (0.12, 1, 0.52))
    ctx.addPath(sheen); ctx.setFillColor(color(0xFFFFFF, 0.14)); ctx.fillPath()

    // Bright frame: the container's corner posts and rails.
    ctx.setLineJoin(.round); ctx.setLineCap(.round)
    ctx.saveGState()
    ctx.setShadow(offset: .zero, blur: 18, color: color(0xBFE3FF, 0.8))
    ctx.setStrokeColor(color(0xF4F9FF, 0.95)); ctx.setLineWidth(11)
    let edges: [(P3, P3)] = [
        ((0, 0, 1), (1, 0, 1)), ((1, 0, 1), (1, 1, 1)), ((1, 1, 1), (0, 1, 1)), ((0, 1, 1), (0, 0, 1)),
        ((0, 1, 0), (1, 1, 0)), ((1, 1, 0), (1, 0, 0)),
        ((0, 1, 0), (0, 1, 1)), ((1, 1, 0), (1, 1, 1)), ((1, 0, 0), (1, 0, 1))
    ]
    for (a, b) in edges { ctx.move(to: iso.p(a)); ctx.addLine(to: iso.p(b)) }
    ctx.strokePath()
    ctx.restoreGState()
    // Corner castings.
    ctx.setFillColor(color(0xFFFFFF))
    let corners: [P3] = [(0, 0, 1), (1, 0, 1), (1, 1, 1), (0, 1, 1), (0, 1, 0), (1, 1, 0), (1, 0, 0)]
    for corner in corners {
        let pt = iso.p(corner)
        ctx.fillEllipse(in: CGRect(x: pt.x - 11, y: pt.y - 11, width: 22, height: 22))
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
        ctx.addPath(shape); ctx.setFillColor(color(0x12194A)); ctx.fillPath()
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
