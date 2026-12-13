// scripts/e2e-macos/virtual-display.m: a 2x (HiDPI) virtual display made the main display, for
// test runs on a runner whose own display has no HiDPI mode (docs/research/macos-metal.md §13).
// CoreGraphics' CGVirtualDisplay (private; Chromium's virtual_display_mac_util and DeskPad use it)
// makes the display, which lasts as long as this process: it prints one line once the display is
// the main one ("main display ID: WxH points, PWxPH pixels, scale S"), or "no virtual display:
// WHY" and exits 1, then waits until stdin closes or a signal ends it. Not part of the product.
//   clang -fobjc-arc -framework Foundation -framework CoreGraphics -framework AppKit \
//       scripts/e2e-macos/virtual-display.m -o virtual-display
//   virtual-display [POINTS_WIDE POINTS_HIGH]   (default 1280 800)
#import <AppKit/AppKit.h>
#import <CoreGraphics/CoreGraphics.h>
#import <Foundation/Foundation.h>
#include <unistd.h>

@interface CGVirtualDisplayDescriptor : NSObject
@property(retain, nonatomic) dispatch_queue_t queue;
@property(retain, nonatomic) NSString *name;
@property(nonatomic) unsigned int maxPixelsWide;
@property(nonatomic) unsigned int maxPixelsHigh;
@property(nonatomic) CGSize sizeInMillimeters;
@property(nonatomic) unsigned int serialNum;
@property(nonatomic) unsigned int productID;
@property(nonatomic) unsigned int vendorID;
@end

@interface CGVirtualDisplayMode : NSObject
- (instancetype)initWithWidth:(unsigned int)width height:(unsigned int)height refreshRate:(double)refreshRate;
@end

@interface CGVirtualDisplaySettings : NSObject
@property(retain, nonatomic) NSArray *modes;
@property(nonatomic) unsigned int hiDPI;
@end

@interface CGVirtualDisplay : NSObject
- (instancetype)initWithDescriptor:(CGVirtualDisplayDescriptor *)descriptor;
- (BOOL)applySettings:(CGVirtualDisplaySettings *)settings;
@property(readonly, nonatomic) unsigned int displayID;
@end

static int fail(NSString *why) {
    printf("no virtual display: %s\n", why.UTF8String);
    fflush(stdout);
    return 1;
}

int main(int argc, const char **argv) {
    @autoreleasepool {
        unsigned int wide = argc > 2 ? (unsigned int)atoi(argv[1]) : 1280, high = argc > 2 ? (unsigned int)atoi(argv[2]) : 800;
        Class descriptorClass = NSClassFromString(@"CGVirtualDisplayDescriptor"), displayClass = NSClassFromString(@"CGVirtualDisplay"),
              modeClass = NSClassFromString(@"CGVirtualDisplayMode"), settingsClass = NSClassFromString(@"CGVirtualDisplaySettings");
        if (!descriptorClass || !displayClass || !modeClass || !settingsClass) return fail(@"CoreGraphics has no CGVirtualDisplay");
        CGVirtualDisplayDescriptor *descriptor = [descriptorClass new];
        descriptor.queue = dispatch_get_main_queue();
        descriptor.name = @"Moono test 2x";
        descriptor.maxPixelsWide = wide * 2;
        descriptor.maxPixelsHigh = high * 2;
        descriptor.sizeInMillimeters = CGSizeMake(wide * 25.4 / 110, high * 25.4 / 110);
        descriptor.serialNum = 0x4d4f;
        descriptor.productID = 0x4f4e;
        descriptor.vendorID = 0x3412;
        CGVirtualDisplay *display = [[displayClass alloc] initWithDescriptor:descriptor];
        if (!display || display.displayID == 0) return fail(@"CGVirtualDisplay refused the descriptor");
        CGVirtualDisplaySettings *settings = [settingsClass new];
        settings.hiDPI = 1;
        settings.modes = @[
            [[modeClass alloc] initWithWidth:wide * 2 height:high * 2 refreshRate:60],
            [[modeClass alloc] initWithWidth:wide height:high refreshRate:60],
        ];
        if (![display applySettings:settings]) return fail(@"applySettings refused the modes");
        CGDirectDisplayID shown = display.displayID;
        // The display lists its modes a moment after it is made.
        CGDisplayModeRef twice = NULL;
        NSDictionary *options = @{(__bridge NSString *)kCGDisplayShowDuplicateLowResolutionModes: @YES};
        for (int tries = 0; tries < 50 && !twice; tries++) {
            NSArray *modes = CFBridgingRelease(CGDisplayCopyAllDisplayModes(shown, (__bridge CFDictionaryRef)options));
            for (id m in modes) {
                CGDisplayModeRef mode = (__bridge CGDisplayModeRef)m;
                if (CGDisplayModeGetWidth(mode) == wide && CGDisplayModeGetHeight(mode) == high && CGDisplayModeGetPixelWidth(mode) == wide * 2) {
                    twice = CGDisplayModeRetain(mode);
                    break;
                }
            }
            if (!twice) [[NSRunLoop mainRunLoop] runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.1]];
        }
        if (!twice) return fail([NSString stringWithFormat:@"display %u lists no %ux%u mode at 2x", shown, wide, high]);
        // Its 2x mode, and the main display: the one at the origin, the others beside it.
        CGDirectDisplayID was = CGMainDisplayID();
        CGDisplayConfigRef config;
        if (CGBeginDisplayConfiguration(&config) != kCGErrorSuccess) return fail(@"CGBeginDisplayConfiguration failed");
        CGConfigureDisplayWithDisplayMode(config, shown, twice, NULL);
        CGConfigureDisplayOrigin(config, shown, 0, 0);
        if (was != shown) CGConfigureDisplayOrigin(config, was, (int32_t)wide, 0);
        CGError error = CGCompleteDisplayConfiguration(config, kCGConfigureForSession);
        CGDisplayModeRelease(twice);
        if (error != kCGErrorSuccess) return fail([NSString stringWithFormat:@"CGCompleteDisplayConfiguration: error %d", error]);
        for (int tries = 0; tries < 50 && CGMainDisplayID() != shown; tries++)
            [[NSRunLoop mainRunLoop] runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.1]];
        if (CGMainDisplayID() != shown) return fail([NSString stringWithFormat:@"display %u made, but %u stays the main display", shown, CGMainDisplayID()]);
        CGDisplayModeRef now = CGDisplayCopyDisplayMode(shown);
        double scale = 0;
        for (NSScreen *screen in NSScreen.screens)
            if ([screen.deviceDescription[@"NSScreenNumber"] unsignedIntValue] == shown) scale = screen.backingScaleFactor;
        printf("main display %u: %zux%zu points, %zux%zu pixels, scale %g\n", shown, CGDisplayModeGetWidth(now), CGDisplayModeGetHeight(now),
            CGDisplayModeGetPixelWidth(now), CGDisplayModeGetPixelHeight(now), scale);
        fflush(stdout);
        CGDisplayModeRelease(now);
        // Until stdin closes (or a signal): the display goes with this process.
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_DEFAULT, 0), ^{
            char b[64];
            while (read(0, b, sizeof b) > 0) {
            }
            exit(0);
        });
        [[NSRunLoop mainRunLoop] run];
    }
    return 0;
}
