class P { static void Main() { System.Console.WriteLine("RESULT managed=" + (System.Environment.GetEnvironmentVariable("FAKE_SETTING") ?? "missing")); } }
