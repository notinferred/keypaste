import java.nio.file.*;
import java.util.*;

/** Calls the shipped class that reads a script's environment, and lists what its temporary folder holds meanwhile. */
public class Probe {
  static final boolean win = System.getProperty("os.name").startsWith("Windows");

  public static void main(String[] a) throws Exception {
    Path tmp = Path.of(System.getProperty("java.io.tmpdir")), script = Path.of(a[0]);
    Set<String> seen = Collections.synchronizedSet(new TreeSet<>());
    Thread t = new Thread(() -> {
      while (true) {
        try (var d = Files.newDirectoryStream(tmp, "ij-shell-env*")) {
          for (Path p : d) seen.add(p.getFileName().toString().replaceAll("[0-9]+", "N") + " " + (win ? "" : Files.getPosixFilePermissions(p))
            + " holds the value: " + Files.readString(p).contains("FAKE_VALUE_123"));
          Thread.sleep(5);
        } catch (Exception e) { }
      }
    });
    t.setDaemon(true);
    t.start();
    Class<?> c = Class.forName("com.intellij.util.ShellEnvironmentReader");
    Object cmd;
    try {
      cmd = a[0].endsWith(".bat") ? c.getMethod("winShellCommand", Path.class, List.class).invoke(null, script, null)
        : c.getMethod("shellCommand", String.class, Path.class, List.class).invoke(null, null, script, null);
    } catch (java.lang.reflect.InvocationTargetException e) {
      System.out.println("cannot run this script here: " + e.getCause());
      return;
    }
    System.out.println("command: " + ((ProcessBuilder) cmd).command());
    long t0 = System.nanoTime();
    try {
      Object pair = c.getMethod("readEnvironment", ProcessBuilder.class, long.class).invoke(null, cmd, 0L);
      Map<?, ?> env = (Map<?, ?>) pair.getClass().getField("first").get(pair);
      System.out.println("value returned: " + env.get("FAKE_SETTING") + ", variables: " + env.size());
    } catch (java.lang.reflect.InvocationTargetException e) {
      System.out.println("failed: " + e.getCause());
    }
    System.out.println("ms: " + (System.nanoTime() - t0) / 1000000);
    seen.forEach(s -> System.out.println("temporary file: " + s));
    try (var d = Files.newDirectoryStream(tmp, "ij-shell-env*")) { System.out.println("left afterwards: " + d.iterator().hasNext()); }
    System.exit(0);
  }
}
