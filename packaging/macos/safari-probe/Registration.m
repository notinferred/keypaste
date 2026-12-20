#import <SafariServices/SafariServices.h>

static SFSafariExtensionState *Query(NSString *identifier, BOOL *missing) {
    __block SFSafariExtensionState *state = nil;
    __block NSError *failure = nil;
    __block BOOL done = NO;
    [SFSafariExtensionManager getStateOfSafariExtensionWithIdentifier:identifier
        completionHandler:^(SFSafariExtensionState *result, NSError *error) {
            state = result;
            failure = error;
            done = YES;
        }];
    NSDate *deadline = [NSDate dateWithTimeIntervalSinceNow:5];
    while (!done && deadline.timeIntervalSinceNow > 0) {
        [NSRunLoop.mainRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:0.05]];
    }
    *missing = !state && [failure.domain isEqualToString:SFErrorDomain] && failure.code == SFErrorNoExtensionFound;
    if (state && !failure) {
        fprintf(stderr, "SafariServices %s enabled=%d\n", identifier.UTF8String, state.enabled);
        return state;
    }
    if (failure) fprintf(stderr, "SafariServices %s %s (%ld)\n", identifier.UTF8String,
                         failure.domain.UTF8String, (long)failure.code);
    else fprintf(stderr, "SafariServices %s returned no state or error\n", identifier.UTF8String);
    return nil;
}

int CheckSafariRegistration(void) {
    @autoreleasepool {
        if (![NSBundle.mainBundle.bundleIdentifier isEqualToString:@"com.keypaste.app"] || !NSThread.isMainThread) {
            fprintf(stderr, "Safari query requires the containing app on its main thread\n");
            return 1;
        }
        BOOL absent = NO;
        Query(@"com.keypaste.app.MissingProbe", &absent);
        SFSafariExtensionState *state = nil;
        for (int attempt = 0; attempt < 4 && !state; attempt++) {
            if (attempt) [NSRunLoop.mainRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:1]];
            BOOL missing = NO;
            state = Query(@"com.keypaste.app.SafariProbe", &missing);
        }
        if (!state || !absent) {
            fprintf(stderr, "Safari registration inconclusive\n");
            return 1;
        }
        if (!state.enabled) {
            fprintf(stderr, "Safari registered the extension, disabled\n");
            return 0;
        }

        fprintf(stderr, "Safari registered the extension, enabled\n");
        [SFSafariApplication dispatchMessageWithName:@"probe" toExtensionWithIdentifier:@"com.keypaste.app.SafariProbe"
            userInfo:nil completionHandler:^(NSError *error) {
                if (error) fprintf(stderr, "Safari dispatch %s (%ld)\n", error.domain.UTF8String, (long)error.code);
            }];
        [NSRunLoop.mainRunLoop runUntilDate:[NSDate dateWithTimeIntervalSinceNow:5]];
        return 0;
    }
}
