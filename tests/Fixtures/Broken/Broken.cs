// Intentionally erroneous fixture: reindexing must commit and report completed_with_issues.
public class Broken : IntentionallyMissingBaseType
{
    public void Run() { IntentionallyMissingMethod(); }
}
