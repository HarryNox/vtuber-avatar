#import <Foundation/Foundation.h>
#import <AppKit/AppKit.h>
#import <AVFoundation/AVFoundation.h>
#import <Vision/Vision.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>

#define VT_HEADER 10
#define VT_REGIONS 12
#define VT_MAXP 40

static VNSequenceRequestHandler *sHandler;
static VNDetectFaceRectanglesRequest *sRectRequest;
static VNDetectFaceLandmarksRequest *sLandmarkRequest;
static uint8_t *sBuffer;
static size_t sBufferSize;

int VT_OutputSize(void) {
    return VT_HEADER + VT_REGIONS * (1 + VT_MAXP * 2);
}

static void WriteRegion(float *out, int index, VNFaceLandmarkRegion2D *region, CGSize size) {
    float *dst = out + VT_HEADER + index * (1 + VT_MAXP * 2);
    if (region == nil) { dst[0] = 0; return; }
    NSUInteger count = MIN(region.pointCount, (NSUInteger)VT_MAXP);
    const CGPoint *pts = [region pointsInImageOfSize:size];
    dst[0] = (float)count;
    for (NSUInteger i = 0; i < count; i++) {
        dst[1 + i * 2] = (float)pts[i].x;
        dst[2 + i * 2] = (float)pts[i].y;
    }
}

int VT_Process(const uint8_t *rgba, int width, int height, int flipRows, float *out, int outCap) {
    if (outCap < VT_OutputSize() || width <= 0 || height <= 0) return -1;
    memset(out, 0, sizeof(float) * VT_OutputSize());
    @autoreleasepool {
        CFTimeInterval start = CACurrentMediaTime();
        if (sHandler == nil) {
            sHandler = [[VNSequenceRequestHandler alloc] init];
            sRectRequest = [[VNDetectFaceRectanglesRequest alloc] init];
            sRectRequest.revision = VNDetectFaceRectanglesRequestRevision3;
            sLandmarkRequest = [[VNDetectFaceLandmarksRequest alloc] init];
            sLandmarkRequest.revision = VNDetectFaceLandmarksRequestRevision3;
            sLandmarkRequest.constellation = VNRequestFaceLandmarksConstellation76Points;
        }
        size_t rowBytes = (size_t)width * 4;
        size_t total = rowBytes * (size_t)height;
        if (sBufferSize < total) {
            free(sBuffer);
            sBuffer = malloc(total);
            sBufferSize = total;
        }
        if (flipRows) {
            for (int y = 0; y < height; y++)
                memcpy(sBuffer + (size_t)y * rowBytes, rgba + (size_t)(height - 1 - y) * rowBytes, rowBytes);
        } else {
            memcpy(sBuffer, rgba, total);
        }

        CVPixelBufferRef pixelBuffer = NULL;
        NSDictionary *attrs = @{ (id)kCVPixelBufferIOSurfacePropertiesKey: @{} };
        if (CVPixelBufferCreate(kCFAllocatorDefault, width, height, kCVPixelFormatType_32BGRA,
                                (__bridge CFDictionaryRef)attrs, &pixelBuffer) != kCVReturnSuccess) return -2;
        CVPixelBufferLockBaseAddress(pixelBuffer, 0);
        uint8_t *base = CVPixelBufferGetBaseAddress(pixelBuffer);
        size_t dstRow = CVPixelBufferGetBytesPerRow(pixelBuffer);
        for (int y = 0; y < height; y++) {
            const uint8_t *s = sBuffer + (size_t)y * rowBytes;
            uint8_t *d = base + (size_t)y * dstRow;
            for (int x = 0; x < width; x++) {
                d[0] = s[2]; d[1] = s[1]; d[2] = s[0]; d[3] = 255;
                s += 4; d += 4;
            }
        }
        CVPixelBufferUnlockBaseAddress(pixelBuffer, 0);

        NSError *error = nil;
        BOOL ok = [sHandler performRequests:@[sRectRequest] onCVPixelBuffer:pixelBuffer error:&error];
        VNFaceObservation *best = nil;
        if (ok) {
            for (VNFaceObservation *obs in sRectRequest.results) {
                CGRect b = obs.boundingBox;
                if (best == nil || b.size.width * b.size.height > best.boundingBox.size.width * best.boundingBox.size.height)
                    best = obs;
            }
        }
        if (best != nil) {
            sLandmarkRequest.inputFaceObservations = @[best];
            ok = [sHandler performRequests:@[sLandmarkRequest] onCVPixelBuffer:pixelBuffer error:&error];
            VNFaceObservation *lm = ok && sLandmarkRequest.results.count > 0 ? sLandmarkRequest.results[0] : nil;
            CGRect b = best.boundingBox;
            out[0] = 1;
            out[1] = best.yaw ? best.yaw.floatValue : 0;
            out[2] = best.pitch ? best.pitch.floatValue : 0;
            out[3] = best.roll ? best.roll.floatValue : 0;
            out[4] = lm ? lm.landmarks.confidence : 0;
            out[5] = (float)(b.origin.x * width);
            out[6] = (float)(b.origin.y * height);
            out[7] = (float)(b.size.width * width);
            out[8] = (float)(b.size.height * height);
            if (lm != nil) {
                VNFaceLandmarks2D *l = lm.landmarks;
                CGSize size = CGSizeMake(width, height);
                WriteRegion(out, 0, l.faceContour, size);
                WriteRegion(out, 1, l.leftEye, size);
                WriteRegion(out, 2, l.rightEye, size);
                WriteRegion(out, 3, l.leftEyebrow, size);
                WriteRegion(out, 4, l.rightEyebrow, size);
                WriteRegion(out, 5, l.nose, size);
                WriteRegion(out, 6, l.noseCrest, size);
                WriteRegion(out, 7, l.medianLine, size);
                WriteRegion(out, 8, l.outerLips, size);
                WriteRegion(out, 9, l.innerLips, size);
                WriteRegion(out, 10, l.leftPupil, size);
                WriteRegion(out, 11, l.rightPupil, size);
            }
        }
        CVPixelBufferRelease(pixelBuffer);
        out[9] = (float)((CACurrentMediaTime() - start) * 1000.0);
        return best != nil ? 1 : 0;
    }
}

static int AuthStatus(AVMediaType type) {
    switch ([AVCaptureDevice authorizationStatusForMediaType:type]) {
        case AVAuthorizationStatusAuthorized: return 1;
        case AVAuthorizationStatusNotDetermined: return 0;
        default: return -1;
    }
}

int VT_CameraAuthStatus(void) { return AuthStatus(AVMediaTypeVideo); }
int VT_MicrophoneAuthStatus(void) { return AuthStatus(AVMediaTypeAudio); }

void VT_RequestCameraAndMicrophone(void) {
    if (AuthStatus(AVMediaTypeVideo) == 0)
        [AVCaptureDevice requestAccessForMediaType:AVMediaTypeVideo completionHandler:^(BOOL granted) {}];
    if (AuthStatus(AVMediaTypeAudio) == 0)
        [AVCaptureDevice requestAccessForMediaType:AVMediaTypeAudio completionHandler:^(BOOL granted) {}];
}

int VT_OpenFileDialog(const char *title, const char *extensions, char *outPath, int outCap) {
    __block int length = 0;
    void (^run)(void) = ^{
        NSOpenPanel *panel = [NSOpenPanel openPanel];
        panel.canChooseFiles = YES;
        panel.canChooseDirectories = NO;
        panel.allowsMultipleSelection = NO;
        if (title) panel.message = [NSString stringWithUTF8String:title];
        if (extensions && extensions[0]) {
            NSMutableArray *types = [NSMutableArray array];
            for (NSString *ext in [[NSString stringWithUTF8String:extensions] componentsSeparatedByString:@","]) {
                UTType *t = [UTType typeWithFilenameExtension:ext];
                if (t) [types addObject:t];
            }
            if (types.count > 0) panel.allowedContentTypes = types;
        }
        if ([panel runModal] == NSModalResponseOK && panel.URL != nil) {
            const char *p = panel.URL.path.fileSystemRepresentation;
            length = (int)strlen(p);
            if (length >= outCap) { length = -1; return; }
            memcpy(outPath, p, length + 1);
        }
    };
    if ([NSThread isMainThread]) run(); else dispatch_sync(dispatch_get_main_queue(), run);
    return length;
}

static id<NSObject> gActivity;

// Keeps macOS from throttling the app (App Nap) while its window is hidden behind OBS.
void VT_BeginLatencyCriticalActivity(void)
{
    if (gActivity != nil) return;
    gActivity = [[NSProcessInfo processInfo] beginActivityWithOptions:(NSActivityUserInitiated | NSActivityLatencyCritical)
                                                               reason:@"Streaming avatar output"];
}
