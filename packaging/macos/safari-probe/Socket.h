#import <Foundation/Foundation.h>
#import <Security/Security.h>
#include <poll.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <unistd.h>

static NSString *const ExtensionID = @"com.keypaste.app.SafariProbe";
static NSString *const ControlID = @"com.keypaste.app.SafariControl";

// Each process must resolve its own signed group through the system.
static NSString *SocketAddress(struct sockaddr_un *address) {
    SecTaskRef task = SecTaskCreateFromSelf(kCFAllocatorDefault);
    if (!task) return nil;
    NSArray *groups = CFBridgingRelease(SecTaskCopyValueForEntitlement(
        task, CFSTR("com.apple.security.application-groups"), NULL));
    CFRelease(task);
    if (groups.count != 1) return nil;
    NSString *group = groups.firstObject;
    NSString *team = [group componentsSeparatedByString:@"."].firstObject;
    if (team.length != 10 || ![group isEqualToString:[team stringByAppendingString:@".com.keypaste"]]) return nil;
    NSURL *container = [NSFileManager.defaultManager containerURLForSecurityApplicationGroupIdentifier:group];
    // On macOS even an invalid group can return a URL.
    if (!container || access(container.fileSystemRepresentation, F_OK) != 0) {
        perror("Group directory access");
        return nil;
    }
    NSURL *file = [container URLByAppendingPathComponent:@"safari-probe.sock"];
    if (![file getFileSystemRepresentation:address->sun_path maxLength:sizeof(address->sun_path)]) return nil;
    address->sun_family = AF_UNIX;
    address->sun_len = sizeof(*address);
    return team;
}

static int ReadByte(int fd) {
    struct pollfd p = { .fd = fd, .events = POLLIN };
    unsigned char byte;
    return poll(&p, 1, 5000) == 1 && read(fd, &byte, 1) == 1 ? byte : -1;
}

static BOOL SendByte(int fd, char byte) {
    return send(fd, &byte, 1, MSG_NOSIGNAL) == 1;
}
