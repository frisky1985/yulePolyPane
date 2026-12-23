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
                {"id":"STKH-001","kind":"StakeholderRequirement","processes":["SYS.1"],"links":[{"type":"refines","target":"SYSR-001"}]}
                ```

                ## System requirement

                ```polypane
                {"id":"SYSR-001","kind":"SystemRequirement","processes":["SYS.2"],"links":[{"type":"allocated_to","target":"SYSA-001"},{"type":"allocated_to","target":"SWER-001"},{"type":"verified_by","target":"SYSQ-001"}]}
                ```
                """,
            ["02-design.md"] = """
                # System and software design

                ## System architecture

                ```polypane
                {"id":"SYSA-001","kind":"SystemArchitecture","processes":["SYS.3"],"links":[{"type":"allocated_to","target":"SWAR-001"},{"type":"verified_by","target":"SYSIT-001"}]}
                ```

                ## Software architecture

                ```polypane
                {"id":"SWAR-001","kind":"SoftwareArchitecture","processes":["SWE.2"],"links":[{"type":"implements","target":"SWDD-001"},{"type":"verified_by","target":"SWIT-001"}]}
                ```

                ## Detailed design

                ```polypane
                {"id":"SWDD-001","kind":"SoftwareDetailedDesign","processes":["SWE.3"],"links":[{"type":"implements","target":"CODE-001"}]}
                ```

                ## Code unit

                ```polypane
                {"id":"CODE-001","kind":"CodeUnit","processes":["SWE.3"],"links":[{"type":"verified_by","target":"UT-001"}]}
                ```
                """,
            ["03-software-requirement.md"] = """
                # Software requirement

                ## Requirement

                ```polypane
                {"id":"SWER-001","kind":"SoftwareRequirement","processes":["SWE.1"],"links":[{"type":"implements","target":"CODE-001"},{"type":"verified_by","target":"SWEQ-001"}]}
                ```
                """,
            ["04-verification.md"] = """
                # Verification

                ## System integration test

                ```polypane
                {"id":"SYSIT-001","kind":"SystemIntegrationTest","processes":["SYS.4"]}
                ```

                ## System qualification test

                ```polypane
                {"id":"SYSQ-001","kind":"SystemQualificationTest","processes":["SYS.5"]}
                ```

                ## Unit test

                ```polypane
                {"id":"UT-001","kind":"UnitTest","processes":["SWE.4"]}
                ```

                ## Software integration test

                ```polypane
                {"id":"SWIT-001","kind":"SoftwareIntegrationTest","processes":["SWE.5"]}
                ```

                ## Software qualification test

                ```polypane
                {"id":"SWEQ-001","kind":"SoftwareQualificationTest","processes":["SWE.6"]}
                ```
                """
        };
}
