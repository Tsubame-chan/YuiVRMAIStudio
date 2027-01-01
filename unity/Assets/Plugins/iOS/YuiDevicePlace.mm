#import <Foundation/Foundation.h>
#import <CoreLocation/CoreLocation.h>
#import <TargetConditionals.h>
#include <string.h>

// Shared Apple source. Core Location and the geocoder always run on the main queue.
// The only data exported to Unity are validated Japanese administrative labels.
@interface YuiPlaceRequest : NSObject <CLLocationManagerDelegate>
@property(nonatomic, strong) CLLocationManager *manager;
@property(nonatomic, strong) CLGeocoder *geocoder;
@property(nonatomic, copy) NSString *result;
@property(nonatomic) BOOL requested;
#if TARGET_OS_IOS
@property(atomic) BOOL awaitingAuthorization;
#endif
- (void)start;
- (void)stop;
@end

static YuiPlaceRequest *activePlace;

@implementation YuiPlaceRequest
- (void)stop {
    self.manager.delegate = nil;
    [self.manager stopUpdatingLocation];
    self.manager = nil;
    [self.geocoder cancelGeocode];
    self.geocoder = nil;
}
- (void)finish:(NSString *)label {
    @synchronized(self) {
        if (self.result != nil) return;
        self.result = label ?: @"";
    }
    [self stop];
}
- (void)start {
    self.manager = [CLLocationManager new];
    self.manager.delegate = self;
    self.manager.desiredAccuracy = kCLLocationAccuracyKilometer;
    if (self.manager.authorizationStatus == kCLAuthorizationStatusNotDetermined)
        [self.manager requestWhenInUseAuthorization];
    else [self locationManagerDidChangeAuthorization:self.manager];
}
- (void)locationManagerDidChangeAuthorization:(CLLocationManager *)manager {
    if (manager != self.manager) return;
    CLAuthorizationStatus status = manager.authorizationStatus;
#if TARGET_OS_IOS
    self.awaitingAuthorization = status == kCLAuthorizationStatusNotDetermined;
#endif
    if (status == kCLAuthorizationStatusDenied || status == kCLAuthorizationStatusRestricted)
        [self finish:nil];
    else if (status != kCLAuthorizationStatusNotDetermined && !self.requested) {
        self.requested = YES;
        [manager requestLocation];
    }
}
- (void)locationManager:(CLLocationManager *)manager didFailWithError:(NSError *)error {
    if (manager == self.manager) [self finish:nil];
}
- (void)locationManager:(CLLocationManager *)manager didUpdateLocations:(NSArray<CLLocation *> *)locations {
    if (manager != self.manager || self.geocoder) return;
    CLLocation *fix = locations.lastObject;
    if (!fix || fix.horizontalAccuracy < 0 || fix.horizontalAccuracy > 15000 ||
        fabs(fix.timestamp.timeIntervalSinceNow) > 300) { [self finish:nil]; return; }
    self.geocoder = [CLGeocoder new];
    __weak YuiPlaceRequest *weakSelf = self;
    [self.geocoder reverseGeocodeLocation:fix preferredLocale:[NSLocale localeWithLocaleIdentifier:@"ja_JP"]
                       completionHandler:^(NSArray<CLPlacemark *> *places, NSError *error) {
        CLPlacemark *p = places.firstObject;
        if (error || ![p.ISOcountryCode isEqualToString:@"JP"]) { [weakSelf finish:nil]; return; }
        NSString *pref = p.administrativeArea;
        NSString *city = p.locality;
        if (!city.length && [p.subLocality hasSuffix:@"区"]) city = p.subLocality;
        NSString *label = (pref.length && city.length) ? [pref stringByAppendingString:city] : nil;
        [weakSelf finish:label];
    }];
}
@end

extern "C" __attribute__((visibility("default"))) void YuiPlace_Begin(void) {
    YuiPlaceRequest *request = [YuiPlaceRequest new];
#if TARGET_OS_IOS
    // Until the main queue resolves authorization, the location budget has not started.
    request.awaitingAuthorization = YES;
#endif
    @synchronized([YuiPlaceRequest class]) { activePlace = request; }
    dispatch_async(dispatch_get_main_queue(), ^{
        @synchronized([YuiPlaceRequest class]) { if (activePlace != request) return; }
        [request start];
    });
}

extern "C" __attribute__((visibility("default"))) int YuiPlace_Poll(char *buffer, int capacity) {
    YuiPlaceRequest *request;
    @synchronized([YuiPlaceRequest class]) { request = activePlace; }
    if (!request || !buffer || capacity < 1) return -1;
    @synchronized(request) {
        NSString *result = request.result;
#if TARGET_OS_IOS
        if (!result && request.awaitingAuthorization) return -2;
#endif
        if (!result) return 0;
        if (!result.length) return -1;
        const char *utf8 = result.UTF8String;
        if (!utf8 || strlen(utf8) >= (size_t)capacity) return -1;
        return (int)strlcpy(buffer, utf8, (size_t)capacity);
    }
}

extern "C" __attribute__((visibility("default"))) void YuiPlace_End(void) {
    YuiPlaceRequest *request;
    @synchronized([YuiPlaceRequest class]) { request = activePlace; activePlace = nil; }
    dispatch_async(dispatch_get_main_queue(), ^{ [request stop]; });
}
