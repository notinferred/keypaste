#import <SafariServices/SafariServices.h>
#import "Socket.h"
#include <fcntl.h>

static int Exchange(char source) {
    struct sockaddr_un address = {0};
    if (!SocketAddress(&address)) {
        fprintf(stderr, "Client could not resolve its group container\n");
        return 1;
    }
    int fd = socket(AF_UNIX, SOCK_STREAM, 0);
    if (fd < 0 || connect(fd, (struct sockaddr *)&address, sizeof(address)) != 0) {
        perror("Client group socket");
        if (fd >= 0) close(fd);
        return 1;
    }
    int status = 1;
    int decision = ReadByte(fd);
    if (decision == 'N') status = 2;
    if (decision == 'Y' && SendByte(fd, source) && ReadByte(fd) == '!') status = 0;
    close(fd);
    return status;
}

@interface SafariWebExtensionHandler : NSObject <NSExtensionRequestHandling>
@end

@implementation SafariWebExtensionHandler

// A direct launch exercises this signed executable without simulating a Safari request.
+ (void)load {
    @autoreleasepool {
        NSArray<NSString *> *args = NSProcessInfo.processInfo.arguments;
        if (args.count == 2 && [args[1] isEqualToString:@"--resolve-group"]) {
            struct sockaddr_un address = {0};
            exit(SocketAddress(&address) ? 0 : 1);
        }
        if (args.count != 3 || ![args[1] isEqualToString:@"--direct-probe"]) return;
        int fd = open(args[2].fileSystemRepresentation, O_RDONLY | O_NOFOLLOW);
        if (fd >= 0 || (errno != EPERM && errno != EACCES)) {
            fprintf(stderr, "Expected sandbox denial for the outside fixture\n");
            exit(1);
        }
        fprintf(stderr, "Sandbox denied the readable outside fixture\n");
        exit(Exchange('D'));
    }
}

- (void)beginRequestWithExtensionContext:(NSExtensionContext *)context {
    NSExtensionItem *item = context.inputItems.firstObject;
    NSDictionary *message = item.userInfo[SFExtensionMessageKey];
    NSString *probe = [message isKindOfClass:NSDictionary.class] ? message[@"probe"] : nil;
    char source = [@"start" isEqual:probe] ? 'R' : [@"ack" isEqual:probe] ? 'A' : 0;
    BOOL received = source && Exchange(source) == 0;
    NSExtensionItem *reply = [NSExtensionItem new];
    reply.userInfo = @{ SFExtensionMessageKey: @{ @"received": @(received) } };
    [context completeRequestReturningItems:@[reply] completionHandler:nil];
}

@end
