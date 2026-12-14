// Gives an isolated LIDGUARD_HOME a password for tests/security/run.ps1.
static class SetPassword
{
    static void Main(string[] args) { Config.SetPassword(args[0]); }
}
