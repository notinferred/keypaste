// How often one pass over /proc/locks misses a held flock, with other locks taken and let go of beside it.
#define _GNU_SOURCE
#include <fcntl.h>
#include <pthread.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/file.h>
#include <sys/stat.h>
#include <unistd.h>
static volatile int stop; static char dir[64]; static long churned;
static void *churn(void *n) { char p[99]; snprintf(p, 99, "%s/churn%ld", dir, (long)n);
  while (!stop) { int f = open(p, O_RDWR | O_CREAT, 0600); flock(f, LOCK_SH); flock(f, LOCK_UN); close(f); __sync_fetch_and_add(&churned, 1); } return 0; }
static char text[1 << 22];
int main(int c, char **v) {
  int fill = atoi(v[1]), threads = atoi(v[2]); size_t size = atol(v[3]); int passes = atoi(v[4]), self = atoi(v[5]);
  strcpy(dir, "/tmp/locksXXXXXX"); mkdtemp(dir); char p[99];
  for (int i = 0; i < fill; i++) { snprintf(p, 99, "%s/f%d", dir, i); flock(open(p, O_RDWR | O_CREAT, 0600), LOCK_SH); if (i % 8 == 0) usleep(200); }
  pthread_t t[16]; for (long i = 0; i < threads; i++) pthread_create(t + i, 0, churn, (void *)i);
  snprintf(p, 99, "%s/claim", dir);
  long miss = 0, ofdmiss = 0, reads = 0, firstmax = 0, bytesmax = 0, runs[9] = {0}, run = 0, four = 0, fours = 0, inlook = 0, onepage = 0, onepagemiss = 0;
  char key[64]; int claim = -1;
  for (int n = 0; n < passes; n++) {
    if (n % 4 == 0) { if (claim >= 0) close(claim); claim = open(p, O_RDWR | O_CREAT, 0600); flock(claim, LOCK_EX | LOCK_NB);
      struct flock l = {.l_type = F_WRLCK}; if (fcntl(claim, F_OFD_SETLK, &l)) perror("ofd"); struct stat s; fstat(claim, &s);
      snprintf(key, 64, ":%lu 0 EOF", s.st_ino); inlook = 0; fours++; }
    int f = open("/proc/locks", O_RDONLY); if (self) flock(f, LOCK_SH); size_t at = 0; ssize_t got; int calls = 0;
    while ((got = pread(f, text + at, size, at)) > 0) { if (!calls++ && got > firstmax) firstmax = got; at += got; }
    text[at] = 0; if (self) flock(f, LOCK_UN); close(f); reads += calls; if (at > bytesmax) bytesmax = at;
    int found = 0; for (char *q = text; (q = strstr(q, key)); q++) { char *b = q; while (b > text && b[-1] != '\n') b--; if (strstr(b, "FLOCK") && strstr(b, "FLOCK") < q) found = 1; }
    if (calls == 1) { onepage++; onepagemiss += !found; }
    if (!found) { miss++; run++; if (++inlook == 4) four++; } else if (run) { runs[run > 8 ? 8 : run]++; run = 0; }
    int g = open(p, O_RDONLY | O_CLOEXEC); struct flock l = {.l_type = F_WRLCK}; fcntl(g, F_OFD_GETLK, &l); ofdmiss += l.l_type == F_UNLCK; close(g);
  }
  stop = 1; for (int i = 0; i < threads; i++) pthread_join(t[i], 0);
  printf("fill %3d churners %d buffer %7zu ownlock %d | passes %d missed %ld (%.4f%%) all-4 %ld of %ld | one-read passes %ld missed %ld | first read at most %ld, list at most %ld bytes, %.1f reads a pass | churns %ld | F_OFD_GETLK missed %ld | runs of misses",
    fill, threads, size, self, passes, miss, 100.0 * miss / passes, four, fours, onepage, onepagemiss, firstmax, bytesmax, (double)reads / passes, churned, ofdmiss);
  for (int i = 1; i < 9; i++) printf(" %ld", runs[i]); puts(""); snprintf(p, 99, "rm -rf %s", dir); return system(p); }
