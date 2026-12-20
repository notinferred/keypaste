#import "Socket.h"

static OSStatus CheckSignature(SecCodeRef peer, NSString *team, NSString *identifier) {
    // Require Developer ID Application, its issuing authority, the team and the exact signing identifier.
    NSString *rule = [NSString stringWithFormat:
        @"anchor apple generic and certificate 1[field.1.2.840.113635.100.6.2.6] exists "
         "and certificate leaf[field.1.2.840.113635.100.6.1.13] exists "
         "and certificate leaf[subject.OU] = \"%@\" and identifier \"%@\"", team, identifier];
    SecRequirementRef requirement = NULL;
    OSStatus status = SecRequirementCreateWithString((__bridge CFStringRef)rule, kSecCSDefaultFlags, &requirement);
    if (status != errSecSuccess) return status;
    status = SecCodeCheckValidity(peer, kSecCSDefaultFlags, requirement);
    CFRelease(requirement);
    return status;
}

static int CheckPeer(int fd, NSString *team) {
    audit_token_t token;
    socklen_t size = sizeof(token);
    if (getsockopt(fd, SOL_LOCAL, LOCAL_PEERTOKEN, &token, &size) != 0 || size != sizeof(token)) {
        perror("Relay peer audit token");
        return -1;
    }

    NSDictionary *attributes = @{ (__bridge NSString *)kSecGuestAttributeAudit:
        [NSData dataWithBytes:&token length:sizeof(token)] };
    SecCodeRef peer = NULL;
    OSStatus status = SecCodeCopyGuestWithAttributes(NULL, (__bridge CFDictionaryRef)attributes,
                                                   kSecCSDefaultFlags, &peer);
    if (status != errSecSuccess) {
        fprintf(stderr, "Relay peer lookup failed (%d)\n", (int)status);
        return -1;
    }

    status = CheckSignature(peer, team, ExtensionID);
    BOOL control = status == errSecCSReqFailed && CheckSignature(peer, team, ControlID) == errSecSuccess;
    CFRelease(peer);
    if (control) return SendByte(fd, 'N') ? 'N' : -1;
    if (status != errSecSuccess) {
        fprintf(stderr, "Unexpected peer signature (%d)\n", (int)status);
        return -1;
    }
    if (!SendByte(fd, 'Y')) return -1;
    int source = ReadByte(fd);
    return SendByte(fd, '!') ? source : -1;
}

int ServeSafariProbe(void) {
    @autoreleasepool {
        struct sockaddr_un address = {0};
        NSString *team = SocketAddress(&address);
        if (!team) {
            fprintf(stderr, "Relay could not resolve its group container\n");
            return 1;
        }
        int server = socket(AF_UNIX, SOCK_STREAM, 0);
        if (server < 0 || bind(server, (struct sockaddr *)&address, sizeof(address)) != 0) {
            perror("Bind relay group socket");
            if (server >= 0) close(server);
            return 1;
        }
        BOOL ready = listen(server, 4) == 0;
        if (ready) fprintf(stderr, "Relay listening in the team group\n");
        else perror("Listen on relay group socket");

        BOOL refused = NO, direct = NO, failed = NO;
        double deadline = NSProcessInfo.processInfo.systemUptime + 90;
        while (ready && !direct && NSProcessInfo.processInfo.systemUptime < deadline) {
            struct pollfd p = { .fd = server, .events = POLLIN };
            int pending = poll(&p, 1, 1000);
            if (pending == 0 || (pending < 0 && errno == EINTR)) continue;
            if (pending < 0) break;
            int client = accept(server, NULL, NULL);
            if (client < 0) break;
            int source = CheckPeer(client, team);
            close(client);
            switch (source) {
                case 'N':
                    refused = YES;
                    fprintf(stderr, "Signature refused the same-team control with a different identifier\n");
                    break;
                case 'D':
                    direct = YES;
                    fprintf(stderr, "Signature accepted the directly launched appex\n");
                    break;
                case 'R':
                    fprintf(stderr, "Signature accepted a Safari native request\n");
                    break;
                case 'A':
                    fprintf(stderr, "Safari JavaScript acknowledged the native response\n");
                    break;
                default:
                    failed = YES;
                    fprintf(stderr, "Relay exchange failed\n");
            }
        }
        close(server);
        unlink(address.sun_path);
        return direct && refused && !failed ? 0 : 1;
    }
}
