// Prepares an isolated LIDGUARD_HOME for tests/security/run.ps1: a throwaway password, and that same
// password written on the cover, so a test copy that is ever left locked can always be unlocked by
// whoever is at the PC.
static class SetPassword
{
    static void Main(string[] args)
    {
        Config.Name = "Security test";
        Config.Note = "Security test copy. Password: " + args[0];
        Config.SetPassword(args[0]);   // saves everything above too
    }
}
