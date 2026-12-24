namespace PolyPane.Core.Traceability;

/// <summary>
/// Sample ASPICE traceability workspace used by the Process view so a folder without
/// polypane declarations can show what a complete SYS.1-SWE.6 chain looks like.
/// </summary>
public static class DemoTraceProject
{
    public const string FolderName = "polypane-demo";

    public static IReadOnlyDictionary<string, string> CreateFiles() =>
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["01-stakeholder-and-system.md"] = """
                # Stakeholder and system requirements

                ## Stakeholder requirement

                ```polypane
                {"id":"STKH-001","kind":"StakeholderRequirement","processes":["SYS.1"],"attributes":{"owner":"product-owner","status":"approved","verification":"inspection"},"links":[{"type":"refines","target":"SYSR-001"}]}
                ```

                ## System requirement

                ```polypane
                {"id":"SYSR-001","kind":"SystemRequirement","processes":["SYS.2"],"attributes":{"owner":"systems-lead","status":"approved","verification":"test"},"links":[{"type":"allocated_to","target":"SYSA-001"},{"type":"allocated_to","target":"SWER-001"},{"type":"verified_by","target":"SYSQ-001"}]}
                ```
                """,
            ["02-design.md"] = """
                # System and software design

                ## System architecture

                ```polypane
                {"id":"SYSA-001","kind":"SystemArchitecture","processes":["SYS.3"],"attributes":{"owner":"architect","status":"approved","verification":"inspection"},"links":[{"type":"allocated_to","target":"SWAR-001"},{"type":"verified_by","target":"SYSIT-001"}]}
                ```

                ## Software architecture

                ```polypane
                {"id":"SWAR-001","kind":"SoftwareArchitecture","processes":["SWE.2"],"attributes":{"owner":"sw-architect","status":"in_review","verification":"inspection"},"links":[{"type":"implements","target":"SWDD-001"},{"type":"verified_by","target":"SWIT-001"}]}
                ```

                ## Detailed design

                ```polypane
                {"id":"SWDD-001","kind":"SoftwareDetailedDesign","processes":["SWE.3"],"attributes":{"owner":"developer","status":"draft","verification":"analysis"},"links":[{"type":"implements","target":"CODE-001"}]}
                ```

                ## Code unit

                ```polypane
                {"id":"CODE-001","kind":"CodeUnit","processes":["SWE.3"],"attributes":{"owner":"developer","status":"approved","verification":"test"},"links":[{"type":"verified_by","target":"UT-001"}]}
                ```
                """,
            ["03-software-requirement.md"] = """
                # Software requirement

                ## Requirement

                ```polypane
                {"id":"SWER-001","kind":"SoftwareRequirement","processes":["SWE.1"],"attributes":{"owner":"systems-lead","status":"approved","verification":"test"},"links":[{"type":"implements","target":"CODE-001"},{"type":"verified_by","target":"SWEQ-001"}]}
                ```
                """,
            ["04-verification.md"] = """
                # Verification

                ## System integration test

                ```polypane
                {"id":"SYSIT-001","kind":"SystemIntegrationTest","processes":["SYS.4"],"attributes":{"owner":"test-lead","status":"approved","verification":"test","result":"pass","executed_at":"2026-12-19","environment":"hil-bench"}}
                ```

                ## System qualification test

                ```polypane
                {"id":"SYSQ-001","kind":"SystemQualificationTest","processes":["SYS.5"],"attributes":{"owner":"test-lead","status":"approved","verification":"test","result":"pass","executed_at":"2026-12-20","environment":"vehicle-bench"}}
                ```

                ## Unit test

                ```polypane
                {"id":"UT-001","kind":"UnitTest","processes":["SWE.4"],"attributes":{"owner":"developer","status":"approved","verification":"test","result":"fail","executed_at":"2026-12-18","environment":"ci-linux"}}
                ```

                ## Software integration test

                ```polypane
                {"id":"SWIT-001","kind":"SoftwareIntegrationTest","processes":["SWE.5"],"attributes":{"owner":"test-lead","status":"in_review","verification":"test","result":"blocked","executed_at":"2026-12-21","environment":"hil-bench"}}
                ```

                ## Software qualification test

                ```polypane
                {"id":"SWEQ-001","kind":"SoftwareQualificationTest","processes":["SWE.6"],"attributes":{"owner":"test-lead","status":"approved","verification":"test"}}
                ```
                """
        };
}
