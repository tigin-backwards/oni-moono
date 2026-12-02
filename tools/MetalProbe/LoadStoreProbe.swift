// Whether Metal's load and store action validation works on this device (.github/workflows/macos.yml,
// docs/research/macos-metal.md §16.8): with MTL_DEBUG_LAYER=1 and
// MTL_DEBUG_LAYER_VALIDATE_LOAD_ACTIONS=1 a DontCare load should clear the attachment to fuchsia, and
// with MTL_DEBUG_LAYER_VALIDATE_STORE_ACTIONS=1 a DontCare store should leave a checkerboard.
// A 16x16 RGBA8 texture is cleared to dark green and stored, then (1) loaded as DontCare with nothing
// drawn and stored, (2) cleared to dark green again and stored as DontCare; each time the texels
// are read back and counted by color. Prints one line a case; exits 0 whatever it finds. Not part
// of the product.

import Foundation
import Metal

guard let device = MTLCreateSystemDefaultDevice(), let queue = device.makeCommandQueue() else {
    print("load-store probe: no Metal device")
    exit(0)
}
let size = 16
let descriptor = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .rgba8Unorm, width: size, height: size, mipmapped: false)
descriptor.usage = [.renderTarget, .shaderRead]
descriptor.storageMode = .shared
let texture = device.makeTexture(descriptor: descriptor)!
let green = MTLClearColor(red: 0, green: 0.25, blue: 0, alpha: 1)

func pass(load: MTLLoadAction, store: MTLStoreAction) {
    let rpd = MTLRenderPassDescriptor()
    rpd.colorAttachments[0].texture = texture
    rpd.colorAttachments[0].loadAction = load
    rpd.colorAttachments[0].storeAction = store
    rpd.colorAttachments[0].clearColor = green
    let buffer = queue.makeCommandBuffer()!
    buffer.makeRenderCommandEncoder(descriptor: rpd)!.endEncoding()
    buffer.commit()
    buffer.waitUntilCompleted()
}

func colors() -> String {
    var texels = [UInt8](repeating: 0, count: size * size * 4)
    texture.getBytes(&texels, bytesPerRow: size * 4, from: MTLRegionMake2D(0, 0, size, size), mipmapLevel: 0)
    var counts: [String: Int] = [:]
    for i in stride(from: 0, to: texels.count, by: 4) {
        counts["(\(texels[i]),\(texels[i + 1]),\(texels[i + 2]))", default: 0] += 1
    }
    return counts.sorted { $0.value > $1.value }.prefix(4).map { "\($0.key) x\($0.value)" }.joined(separator: ", ")
}

let env = ProcessInfo.processInfo.environment
print("load-store probe: \(device.name), MTL_DEBUG_LAYER=\(env["MTL_DEBUG_LAYER"] ?? "-"), load validation \(env["MTL_DEBUG_LAYER_VALIDATE_LOAD_ACTIONS"] ?? "-"), store validation \(env["MTL_DEBUG_LAYER_VALIDATE_STORE_ACTIONS"] ?? "-")")
pass(load: .clear, store: .store)
print("load-store probe: cleared to (0,64,0) and stored: \(colors())")
pass(load: .dontCare, store: .store)
print("load-store probe: then loaded as DontCare, stored: \(colors()) (validation paints fuchsia (255,0,255))")
pass(load: .clear, store: .dontCare)
print("load-store probe: cleared again, stored as DontCare: \(colors()) (validation leaves a checkerboard)")
