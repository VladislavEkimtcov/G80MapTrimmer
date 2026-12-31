// Draws the app's icon:  swift mac/icon.swift <out.png> <size>
import AppKit
let n = CGFloat(Double(CommandLine.arguments[2])!), r = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(n), pixelsHigh: Int(n), bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: r)
let g = NSGraphicsContext.current!.cgContext
g.scaleBy(x: n / 1024, y: n / 1024)
func c(_ h: Int, _ a: CGFloat = 1) -> CGColor { return CGColor(red: CGFloat(h >> 16) / 255, green: CGFloat(h >> 8 & 255) / 255, blue: CGFloat(h & 255) / 255, alpha: a) }
// an SD card with a map on it, and the part that stays
let card = CGMutablePath(); card.move(to: CGPoint(x: 190, y: 130)); card.addLine(to: CGPoint(x: 190, y: 894)); card.addLine(to: CGPoint(x: 660, y: 894)); card.addLine(to: CGPoint(x: 834, y: 720)); card.addLine(to: CGPoint(x: 834, y: 130)); card.closeSubpath()
g.setLineJoin(.round); g.setFillColor(c(0x24303c)); g.setStrokeColor(c(0x24303c)); g.setLineWidth(90); g.addPath(card); g.drawPath(using: .fillStroke)
g.setFillColor(c(0xd9b45a)); for i in 0..<5 { g.fill(CGRect(x: 240 + CGFloat(i) * 78, y: 740, width: 46, height: 130)) }
let map = CGRect(x: 210, y: 150, width: 604, height: 520)
g.setFillColor(c(0x3d4d5c)); g.fill(map)
g.saveGState(); g.clip(to: map); g.setStrokeColor(c(0x7f93a5)); g.setLineWidth(20)
for (a, b, d, e) in [(210, 300, 814, 380), (210, 560, 814, 500), (330, 150, 380, 670), (640, 150, 560, 670), (210, 180, 814, 640)] as [(CGFloat, CGFloat, CGFloat, CGFloat)] { g.move(to: CGPoint(x: a, y: b)); g.addLine(to: CGPoint(x: d, y: e)) }
g.strokePath(); g.restoreGState()
let keep = CGRect(x: 350, y: 250, width: 330, height: 300)
g.setFillColor(c(0x2f7df6, 0.55)); g.fill(keep); g.setStrokeColor(c(0xffffff)); g.setLineWidth(26); g.setLineDash(phase: 0, lengths: [62, 40]); g.stroke(keep)
try! r.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: CommandLine.arguments[1]))
