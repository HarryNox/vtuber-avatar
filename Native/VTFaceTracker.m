#import <Foundation/Foundation.h>
#import <AppKit/AppKit.h>
#import <AVFoundation/AVFoundation.h>
#import <Vision/Vision.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>
#import <Accelerate/Accelerate.h>

#define VT_HEADER 17
#define VT_REGIONS 12
#define VT_MAXP 40

// Header layout (floats):
//  0 1 when a face was found, 1-3 yaw, pitch, roll from the face detector (radians)
//  4 landmark confidence, 5-8 face box in pixels (x, y from the bottom, w, h), 9 processing time (ms)
//  10 mean per-point precision estimate of the landmarks (Vision's own error estimate)
//  11 detector confidence, 12 mean brightness of the face (0-255, before brightening), 13 brightness gain applied
//  14 noise level of the face (standard deviation in 0-255 units, before smoothing), 15 1 when the frame was smoothed
//  16 smallest distance of a landmark to the image border, in face-box widths (negative when outside the picture)

enum { VT_OptEnhance = 0, VT_OptEnhanceTarget = 1, VT_OptDenoise = 2, VT_OptCount = 3 };
// Brightening on, face brightness target, noise level from which the frame is smoothed (0 = never).
static float sOptions[VT_OptCount] = { 1, 110, 2.8f };

static VNSequenceRequestHandler *sHandler;
static VNDetectFaceRectanglesRequest *sRectRequest;
static VNDetectFaceLandmarksRequest *sLandmarkRequest;
static uint8_t *sBuffer;
static size_t sBufferSize;
static uint8_t *sSmoothBuffer;
static size_t sSmoothBufferSize;

// The face of the previous frames, in normalized image coordinates (origin bottom-left).
static BOOL sHasLast;
static CGRect sLastBox;
static int sMissed;
static float sGain = 1.f;
static uint8_t sLut[256];
static float sLutGain = -1.f;

int VT_OutputSize(void) {
    return VT_HEADER + VT_REGIONS * (1 + VT_MAXP * 2);
}

void VT_SetOption(int key, float value) {
    if (key >= 0 && key < VT_OptCount) sOptions[key] = value;
}

void VT_ResetTracking(void) {
    sHasLast = NO;
    sMissed = 0;
    sGain = 1.f;
}

static void WriteRegion(float *out, int index, VNFaceLandmarkRegion2D *region, CGSize size,
                        double *precisionSum, int *precisionCount, float *margin) {
    float *dst = out + VT_HEADER + index * (1 + VT_MAXP * 2);
    if (region == nil) { dst[0] = 0; return; }
    NSUInteger count = MIN(region.pointCount, (NSUInteger)VT_MAXP);
    const CGPoint *pts = [region pointsInImageOfSize:size];
    dst[0] = (float)count;
    for (NSUInteger i = 0; i < count; i++) {
        dst[1 + i * 2] = (float)pts[i].x;
        dst[2 + i * 2] = (float)pts[i].y;
        float m = (float)MIN(MIN(pts[i].x, size.width - pts[i].x), MIN(pts[i].y, size.height - pts[i].y));
        if (m < *margin) *margin = m;
    }
    for (NSNumber *p in region.precisionEstimatesPerPoint) { *precisionSum += p.doubleValue; (*precisionCount)++; }
}

// Pixel bounds of the inner part of a normalized box (mostly skin, little hair or background) in a top-down image.
static BOOL InnerBounds(CGRect box, int width, int height, int border, int *x0, int *x1, int *y0, int *y1) {
    *x0 = MAX(border, (int)(box.origin.x * width));
    *x1 = MIN(width - border, (int)((box.origin.x + box.size.width) * width));
    *y0 = MAX(border, (int)((1 - box.origin.y - box.size.height) * height));
    *y1 = MIN(height - border, (int)((1 - box.origin.y) * height));
    int ix = (*x1 - *x0) / 5, iy = (*y1 - *y0) / 5;
    *x0 += ix; *x1 -= ix; *y0 += iy; *y1 -= iy;
    return *x1 - *x0 >= 8 && *y1 - *y0 >= 8;
}

static float BoxBrightness(const uint8_t *rgba, int width, int height, CGRect box) {
    int x0, x1, y0, y1;
    if (!InnerBounds(box, width, height, 0, &x0, &x1, &y0, &y1)) return -1;
    int step = MAX(1, (x1 - x0) / 24);
    double sum = 0; int n = 0;
    for (int y = y0; y < y1; y += step) {
        const uint8_t *row = rgba + (size_t)y * width * 4;
        for (int x = x0; x < x1; x += step) {
            const uint8_t *p = row + x * 4;
            sum += 0.299 * p[0] + 0.587 * p[1] + 0.114 * p[2];
            n++;
        }
    }
    return n > 0 ? (float)(sum / n) : -1;
}

// Noise of the face area: Immerkaer's estimate of the standard deviation of Gaussian noise, on the green channel.
static float BoxNoise(const uint8_t *rgba, int width, int height, CGRect box) {
    int x0, x1, y0, y1;
    if (!InnerBounds(box, width, height, 1, &x0, &x1, &y0, &y1)) return -1;
    size_t stride = (size_t)width * 4;
    double sum = 0; long n = 0;
    for (int y = y0; y < y1; y++) {
        const uint8_t *r1 = rgba + (size_t)y * stride + 1, *r0 = r1 - stride, *r2 = r1 + stride;
        for (int x = x0; x < x1; x++) {
            int i = x * 4;
            int v = r0[i - 4] - 2 * r0[i] + r0[i + 4]
                  - 2 * r1[i - 4] + 4 * r1[i] - 2 * r1[i + 4]
                  + r2[i - 4] - 2 * r2[i] + r2[i + 4];
            sum += abs(v); n++;
        }
    }
    return n > 0 ? (float)(sum * sqrt(M_PI / 2) / (6.0 * n)) : -1;
}

static void BuildLut(float gain) {
    if (fabsf(gain - sLutGain) < 0.01f) return;
    sLutGain = gain;
    for (int i = 0; i < 256; i++) {
        // Gain with a soft shoulder so that bright areas are not clipped hard.
        float x = i / 255.f * gain;
        float y = x < 0.8f ? x : 0.8f + 0.2f * (1.f - expf(-(x - 0.8f) / 0.2f));
        sLut[i] = (uint8_t)lrintf(fminf(1.f, y) * 255.f);
    }
}

static float Overlap(CGRect a, CGRect b) {
    CGRect i = CGRectIntersection(a, b);
    if (CGRectIsNull(i)) return 0;
    return (float)(i.size.width * i.size.height / MIN(a.size.width * a.size.height, b.size.width * b.size.height));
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

        // Low light: brighten the frame until the face reaches a usable level (at most 3x), following the face brightness
        // slowly so that it does not flicker. Without a face yet, the middle of the picture stands in for it.
        CGRect measure = sHasLast ? sLastBox : CGRectMake(0.25, 0.2, 0.5, 0.6);
        float brightness = BoxBrightness(sBuffer, width, height, measure);
        float noise = BoxNoise(sBuffer, width, height, measure);
        if (sOptions[VT_OptEnhance] > 0 && brightness >= 0) {
            float want = fminf(3.f, fmaxf(1.f, sOptions[VT_OptEnhanceTarget] / fmaxf(brightness, 1.f)));
            // Near black there is too little signal left: brightening it only makes Vision see faces in the dark.
            float usable = fminf(1.f, fmaxf(0.f, (brightness - 12.f) / 13.f));
            want = 1.f + (want - 1.f) * usable;
            sGain += (want - sGain) * 0.15f;
        } else {
            sGain = 1.f;
        }
        BOOL enhance = sGain > 1.05f;
        if (enhance) BuildLut(sGain);
        // Sensor noise (dim rooms, high camera gain) makes the landmarks jump; a light smoothing removes most of it.
        // Only done when the face is noisy, because it slightly softens a clean picture.
        BOOL smooth = sOptions[VT_OptDenoise] > 0 && noise * (enhance ? sGain : 1.f) >= sOptions[VT_OptDenoise];

        CVPixelBufferRef pixelBuffer = NULL;
        NSDictionary *attrs = @{ (id)kCVPixelBufferIOSurfacePropertiesKey: @{} };
        if (CVPixelBufferCreate(kCFAllocatorDefault, width, height, kCVPixelFormatType_32BGRA,
                                (__bridge CFDictionaryRef)attrs, &pixelBuffer) != kCVReturnSuccess) return -2;
        CVPixelBufferLockBaseAddress(pixelBuffer, 0);
        uint8_t *base = CVPixelBufferGetBaseAddress(pixelBuffer);
        size_t dstRow = CVPixelBufferGetBytesPerRow(pixelBuffer);
        if (smooth) {
            if (sSmoothBufferSize < total) {
                free(sSmoothBuffer);
                sSmoothBuffer = malloc(total);
                sSmoothBufferSize = total;
            }
            vImage_Buffer src = { sBuffer, (vImagePixelCount)height, (vImagePixelCount)width, rowBytes };
            vImage_Buffer dst = { sSmoothBuffer, (vImagePixelCount)height, (vImagePixelCount)width, rowBytes };
            if (vImageTentConvolve_ARGB8888(&src, &dst, NULL, 0, 0, 3, 3, NULL, kvImageEdgeExtend) != kvImageNoError) smooth = NO;
        }
        const uint8_t *pixels = smooth ? sSmoothBuffer : sBuffer;
        for (int y = 0; y < height; y++) {
            const uint8_t *s = pixels + (size_t)y * rowBytes;
            uint8_t *d = base + (size_t)y * dstRow;
            if (enhance) {
                for (int x = 0; x < width; x++) {
                    d[0] = sLut[s[2]]; d[1] = sLut[s[1]]; d[2] = sLut[s[0]]; d[3] = 255;
                    s += 4; d += 4;
                }
            } else {
                for (int x = 0; x < width; x++) {
                    d[0] = s[2]; d[1] = s[1]; d[2] = s[0]; d[3] = 255;
                    s += 4; d += 4;
                }
            }
        }
        CVPixelBufferUnlockBaseAddress(pixelBuffer, 0);

        NSError *error = nil;
        BOOL ok = [sHandler performRequests:@[sRectRequest] onCVPixelBuffer:pixelBuffer error:&error];
        VNFaceObservation *best = nil;
        float bestScore = 0;
        if (ok) {
            for (VNFaceObservation *obs in sRectRequest.results) {
                CGRect b = obs.boundingBox;
                // Prefer the face of the previous frames over a larger face that just appeared, then the largest one.
                float score = (float)(b.size.width * b.size.height) * (sHasLast ? 1.f + 4.f * Overlap(b, sLastBox) : 1.f);
                if (best == nil || score > bestScore) { best = obs; bestScore = score; }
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
            out[11] = best.confidence;
            if (lm != nil) {
                VNFaceLandmarks2D *l = lm.landmarks;
                CGSize size = CGSizeMake(width, height);
                double ps = 0; int pc = 0;
                float margin = 1e9f;
                WriteRegion(out, 0, l.faceContour, size, &ps, &pc, &margin);
                WriteRegion(out, 1, l.leftEye, size, &ps, &pc, &margin);
                WriteRegion(out, 2, l.rightEye, size, &ps, &pc, &margin);
                WriteRegion(out, 3, l.leftEyebrow, size, &ps, &pc, &margin);
                WriteRegion(out, 4, l.rightEyebrow, size, &ps, &pc, &margin);
                WriteRegion(out, 5, l.nose, size, &ps, &pc, &margin);
                WriteRegion(out, 6, l.noseCrest, size, &ps, &pc, &margin);
                WriteRegion(out, 7, l.medianLine, size, &ps, &pc, &margin);
                WriteRegion(out, 8, l.outerLips, size, &ps, &pc, &margin);
                WriteRegion(out, 9, l.innerLips, size, &ps, &pc, &margin);
                WriteRegion(out, 10, l.leftPupil, size, &ps, &pc, &margin);
                WriteRegion(out, 11, l.rightPupil, size, &ps, &pc, &margin);
                out[10] = pc > 0 ? (float)(ps / pc) : 0;
                out[16] = (float)(margin / fmax(1.0, b.size.width * width));
            }
            sLastBox = b;
            sHasLast = YES;
            sMissed = 0;
        } else if (sHasLast && ++sMissed > 15) {
            sHasLast = NO;
        }
        out[12] = brightness;
        out[13] = enhance ? sGain : 1.f;
        out[14] = noise;
        out[15] = smooth ? 1 : 0;

        CVPixelBufferRelease(pixelBuffer);
        out[9] = (float)((CACurrentMediaTime() - start) * 1000.0);
        return best != nil ? 1 : 0;
    }
}

// ---------------------------------------------------------------------------------------------------------------
// Upper body and hands. Runs on its own worker thread (with its own Vision handler), in parallel with the face pass.
//
// VT_ProcessBody output (floats):
//  0 1 when a body was found, 1 processing time (ms), 2 image width, 3 image height, 4 number of hands, 5 brightness gain used
//  6-7 reserved
//  8.. 19 body joints x (x, y, confidence), pixels with y from the bottom, in VTBodyJoint order
//  then 2 hands x (1 when valid, chirality (-1 left, 1 right, 0 unknown), confidence, 21 x (x, y, confidence))
// VT_ProcessBody3D output: 0 found, 1 ms, 2 body height (m), 3 1 when the height was measured,
//  4.. 17 joints x (x, y, z) in metres relative to the root (x = the person's left, y up, z towards the camera)
#define VT_BODY_HEADER 8
#define VT_BODY_JOINTS 19
#define VT_HAND_POINTS 21
#define VT_HAND_STRIDE (3 + VT_HAND_POINTS * 3)
#define VT_BODY3D_JOINTS 17

int VT_BodyOutputSize(void) { return VT_BODY_HEADER + VT_BODY_JOINTS * 3 + 2 * VT_HAND_STRIDE; }
int VT_Body3DOutputSize(void) { return 4 + VT_BODY3D_JOINTS * 3; }

typedef struct {
    VNSequenceRequestHandler *handler;
    uint8_t *buffer;
    size_t size;
    uint8_t lut[256];
    float lutGain;
} BodyPass;

static BodyPass sBody2D, sBody3D;
static VNDetectHumanBodyPoseRequest *sBodyRequest;
static VNDetectHumanHandPoseRequest *sHandRequest;
static id sBody3DRequest;

// Copies the RGBA frame into a new BGRA pixel buffer, brightened like the face pass (the face pass owns the gain).
static CVPixelBufferRef MakeBodyPixelBuffer(BodyPass *pass, const uint8_t *rgba, int width, int height, int flipRows, float *gainOut) {
    size_t rowBytes = (size_t)width * 4;
    float gain = sOptions[VT_OptEnhance] > 0 ? sGain : 1.f;
    BOOL enhance = gain > 1.05f;
    if (enhance && fabsf(gain - pass->lutGain) >= 0.01f) {
        pass->lutGain = gain;
        for (int i = 0; i < 256; i++) {
            float x = i / 255.f * gain;
            float y = x < 0.8f ? x : 0.8f + 0.2f * (1.f - expf(-(x - 0.8f) / 0.2f));
            pass->lut[i] = (uint8_t)lrintf(fminf(1.f, y) * 255.f);
        }
    }
    *gainOut = enhance ? gain : 1.f;
    CVPixelBufferRef pixelBuffer = NULL;
    NSDictionary *attrs = @{ (id)kCVPixelBufferIOSurfacePropertiesKey: @{} };
    if (CVPixelBufferCreate(kCFAllocatorDefault, width, height, kCVPixelFormatType_32BGRA,
                            (__bridge CFDictionaryRef)attrs, &pixelBuffer) != kCVReturnSuccess) return NULL;
    CVPixelBufferLockBaseAddress(pixelBuffer, 0);
    uint8_t *base = CVPixelBufferGetBaseAddress(pixelBuffer);
    size_t dstRow = CVPixelBufferGetBytesPerRow(pixelBuffer);
    for (int y = 0; y < height; y++) {
        const uint8_t *s = rgba + (size_t)(flipRows ? height - 1 - y : y) * rowBytes;
        uint8_t *d = base + (size_t)y * dstRow;
        if (enhance) {
            const uint8_t *lut = pass->lut;
            for (int x = 0; x < width; x++) { d[0] = lut[s[2]]; d[1] = lut[s[1]]; d[2] = lut[s[0]]; d[3] = 255; s += 4; d += 4; }
        } else {
            for (int x = 0; x < width; x++) { d[0] = s[2]; d[1] = s[1]; d[2] = s[0]; d[3] = 255; s += 4; d += 4; }
        }
    }
    CVPixelBufferUnlockBaseAddress(pixelBuffer, 0);
    return pixelBuffer;
}

static void WritePoint(float *dst, VNRecognizedPoint *p, int width, int height) {
    if (p == nil || p.confidence <= 0) { dst[0] = dst[1] = dst[2] = 0; return; }
    dst[0] = (float)(p.location.x * width);
    dst[1] = (float)(p.location.y * height);
    dst[2] = p.confidence;
}

// flags: 1 = body joints, 2 = hands
int VT_ProcessBody(const uint8_t *rgba, int width, int height, int flipRows, int flags, float *out, int outCap) {
    if (outCap < VT_BodyOutputSize() || width <= 0 || height <= 0) return -1;
    memset(out, 0, sizeof(float) * VT_BodyOutputSize());
    @autoreleasepool {
        CFTimeInterval start = CACurrentMediaTime();
        if (sBody2D.handler == nil) {
            sBody2D.handler = [[VNSequenceRequestHandler alloc] init];
            sBody2D.lutGain = -1.f;
            sBodyRequest = [[VNDetectHumanBodyPoseRequest alloc] init];
            sHandRequest = [[VNDetectHumanHandPoseRequest alloc] init];
            sHandRequest.maximumHandCount = 2;
        }
        float gain = 1.f;
        CVPixelBufferRef pixelBuffer = MakeBodyPixelBuffer(&sBody2D, rgba, width, height, flipRows, &gain);
        if (pixelBuffer == NULL) return -2;
        out[2] = width; out[3] = height; out[5] = gain;
        NSError *error = nil;
        int found = 0;
        if (flags & 1) {
            static VNHumanBodyPoseObservationJointName names[VT_BODY_JOINTS];
            static BOOL namesReady;
            if (!namesReady) {
                VNHumanBodyPoseObservationJointName n[VT_BODY_JOINTS] = {
                    VNHumanBodyPoseObservationJointNameNose, VNHumanBodyPoseObservationJointNameLeftEye, VNHumanBodyPoseObservationJointNameRightEye,
                    VNHumanBodyPoseObservationJointNameLeftEar, VNHumanBodyPoseObservationJointNameRightEar, VNHumanBodyPoseObservationJointNameNeck,
                    VNHumanBodyPoseObservationJointNameLeftShoulder, VNHumanBodyPoseObservationJointNameRightShoulder,
                    VNHumanBodyPoseObservationJointNameLeftElbow, VNHumanBodyPoseObservationJointNameRightElbow,
                    VNHumanBodyPoseObservationJointNameLeftWrist, VNHumanBodyPoseObservationJointNameRightWrist,
                    VNHumanBodyPoseObservationJointNameRoot, VNHumanBodyPoseObservationJointNameLeftHip, VNHumanBodyPoseObservationJointNameRightHip,
                    VNHumanBodyPoseObservationJointNameLeftKnee, VNHumanBodyPoseObservationJointNameRightKnee,
                    VNHumanBodyPoseObservationJointNameLeftAnkle, VNHumanBodyPoseObservationJointNameRightAnkle };
                for (int i = 0; i < VT_BODY_JOINTS; i++) names[i] = n[i];
                namesReady = YES;
            }
            if ([sBody2D.handler performRequests:@[sBodyRequest] onCVPixelBuffer:pixelBuffer error:&error]) {
                // Several people: keep the one whose shoulders are widest (the person in front of the camera).
                VNHumanBodyPoseObservation *best = nil;
                float bestWidth = -1;
                for (VNHumanBodyPoseObservation *o in sBodyRequest.results) {
                    VNRecognizedPoint *l = [o recognizedPointForJointName:VNHumanBodyPoseObservationJointNameLeftShoulder error:nil];
                    VNRecognizedPoint *r = [o recognizedPointForJointName:VNHumanBodyPoseObservationJointNameRightShoulder error:nil];
                    float w = (l.confidence > 0.1f && r.confidence > 0.1f) ? (float)hypot((l.location.x - r.location.x) * width, (l.location.y - r.location.y) * height) : 0;
                    if (best == nil || w > bestWidth) { best = o; bestWidth = w; }
                }
                if (best != nil) {
                    found = 1;
                    for (int i = 0; i < VT_BODY_JOINTS; i++)
                        WritePoint(out + VT_BODY_HEADER + i * 3, [best recognizedPointForJointName:names[i] error:nil], width, height);
                }
            }
        }
        out[0] = found;
        if (flags & 2) {
            static VNHumanHandPoseObservationJointName handNames[VT_HAND_POINTS];
            static BOOL handReady;
            if (!handReady) {
                VNHumanHandPoseObservationJointName n[VT_HAND_POINTS] = {
                    VNHumanHandPoseObservationJointNameWrist,
                    VNHumanHandPoseObservationJointNameThumbCMC, VNHumanHandPoseObservationJointNameThumbMP, VNHumanHandPoseObservationJointNameThumbIP, VNHumanHandPoseObservationJointNameThumbTip,
                    VNHumanHandPoseObservationJointNameIndexMCP, VNHumanHandPoseObservationJointNameIndexPIP, VNHumanHandPoseObservationJointNameIndexDIP, VNHumanHandPoseObservationJointNameIndexTip,
                    VNHumanHandPoseObservationJointNameMiddleMCP, VNHumanHandPoseObservationJointNameMiddlePIP, VNHumanHandPoseObservationJointNameMiddleDIP, VNHumanHandPoseObservationJointNameMiddleTip,
                    VNHumanHandPoseObservationJointNameRingMCP, VNHumanHandPoseObservationJointNameRingPIP, VNHumanHandPoseObservationJointNameRingDIP, VNHumanHandPoseObservationJointNameRingTip,
                    VNHumanHandPoseObservationJointNameLittleMCP, VNHumanHandPoseObservationJointNameLittlePIP, VNHumanHandPoseObservationJointNameLittleDIP, VNHumanHandPoseObservationJointNameLittleTip };
                for (int i = 0; i < VT_HAND_POINTS; i++) handNames[i] = n[i];
                handReady = YES;
            }
            if ([sBody2D.handler performRequests:@[sHandRequest] onCVPixelBuffer:pixelBuffer error:&error]) {
                int count = 0;
                for (VNHumanHandPoseObservation *h in sHandRequest.results) {
                    if (count >= 2) break;
                    float *dst = out + VT_BODY_HEADER + VT_BODY_JOINTS * 3 + count * VT_HAND_STRIDE;
                    dst[0] = 1;
                    dst[1] = h.chirality == VNChiralityLeft ? -1 : h.chirality == VNChiralityRight ? 1 : 0;
                    dst[2] = h.confidence;
                    for (int i = 0; i < VT_HAND_POINTS; i++)
                        WritePoint(dst + 3 + i * 3, [h recognizedPointForJointName:handNames[i] error:nil], width, height);
                    count++;
                }
                out[4] = count;
            }
        }
        CVPixelBufferRelease(pixelBuffer);
        out[1] = (float)((CACurrentMediaTime() - start) * 1000.0);
        return found;
    }
}

int VT_Body3DAvailable(void) {
    if (@available(macOS 14.0, *)) return 1;
    return 0;
}

int VT_ProcessBody3D(const uint8_t *rgba, int width, int height, int flipRows, float *out, int outCap) {
    if (outCap < VT_Body3DOutputSize() || width <= 0 || height <= 0) return -1;
    memset(out, 0, sizeof(float) * VT_Body3DOutputSize());
    if (@available(macOS 14.0, *)) {
        @autoreleasepool {
            CFTimeInterval start = CACurrentMediaTime();
            if (sBody3D.handler == nil) {
                sBody3D.handler = [[VNSequenceRequestHandler alloc] init];
                sBody3D.lutGain = -1.f;
                sBody3DRequest = [[VNDetectHumanBodyPose3DRequest alloc] initWithCompletionHandler:nil];
            }
            float gain = 1.f;
            CVPixelBufferRef pixelBuffer = MakeBodyPixelBuffer(&sBody3D, rgba, width, height, flipRows, &gain);
            if (pixelBuffer == NULL) return -2;
            VNDetectHumanBodyPose3DRequest *request = sBody3DRequest;
            NSError *error = nil;
            int found = 0;
            if ([sBody3D.handler performRequests:@[request] onCVPixelBuffer:pixelBuffer error:&error] && request.results.count > 0) {
                VNHumanBodyPose3DObservation *o = request.results[0];
                VNHumanBodyPose3DObservationJointName names[VT_BODY3D_JOINTS] = {
                    VNHumanBodyPose3DObservationJointNameTopHead, VNHumanBodyPose3DObservationJointNameCenterHead, VNHumanBodyPose3DObservationJointNameCenterShoulder,
                    VNHumanBodyPose3DObservationJointNameLeftShoulder, VNHumanBodyPose3DObservationJointNameRightShoulder,
                    VNHumanBodyPose3DObservationJointNameLeftElbow, VNHumanBodyPose3DObservationJointNameRightElbow,
                    VNHumanBodyPose3DObservationJointNameLeftWrist, VNHumanBodyPose3DObservationJointNameRightWrist,
                    VNHumanBodyPose3DObservationJointNameSpine, VNHumanBodyPose3DObservationJointNameRoot,
                    VNHumanBodyPose3DObservationJointNameLeftHip, VNHumanBodyPose3DObservationJointNameRightHip,
                    VNHumanBodyPose3DObservationJointNameLeftKnee, VNHumanBodyPose3DObservationJointNameRightKnee,
                    VNHumanBodyPose3DObservationJointNameLeftAnkle, VNHumanBodyPose3DObservationJointNameRightAnkle };
                found = 1;
                out[2] = o.bodyHeight;
                out[3] = o.heightEstimation == VNHumanBodyPose3DObservationHeightEstimationMeasured ? 1 : 0;
                for (int i = 0; i < VT_BODY3D_JOINTS; i++) {
                    VNHumanBodyRecognizedPoint3D *p = [o recognizedPointForJointName:names[i] error:nil];
                    if (p == nil) continue;
                    simd_float4 c = p.position.columns[3];
                    out[4 + i * 3] = c.x; out[5 + i * 3] = c.y; out[6 + i * 3] = c.z;
                }
            }
            out[0] = found;
            CVPixelBufferRelease(pixelBuffer);
            out[1] = (float)((CACurrentMediaTime() - start) * 1000.0);
            return found;
        }
    }
    return 0;
}

void VT_ResetBody(void) {
    if (sBody2D.handler != nil) sBody2D.handler = [[VNSequenceRequestHandler alloc] init];
    if (sBody3D.handler != nil) sBody3D.handler = [[VNSequenceRequestHandler alloc] init];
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
