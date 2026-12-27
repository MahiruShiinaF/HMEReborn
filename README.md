# HMEReborn v1.0.15

Server plugin for SCP:SL 15 / LabAPI 2.0 / .NET Framework 4.8. Derived from Michal78900 and Smer4k. See NOTICE.md for attribution and dependency versions.

## Install

For a fresh installation run ./Get-Dependencies.ps1 with PowerShell 7. Copy the DLLs from deps into LabAPI/dependencies, then place HMEReborn.dll in the LabAPI plugin directory for your port. Do not load ProjectMER.dll alongside it. Existing maps and schematics remain under LabAPI/configs/ProjectMER. Restart and check the version. See RELEASE.en.md for configuration and verification.

## Build from the source archive

Use PowerShell 7, a current .NET SDK and Mono.Cecil 0.11.5. Supply your own compatible dedicated server Managed directory. Run from the extracted source root:

    ./Get-Dependencies.ps1
    ./Build.ps1 -GameManaged 'PATH/SCPSL_Data/Managed' -Cecil 'PATH/Mono.Cecil.dll'

Output: ProjectMER/bin/Release/net48/HMEReborn.dll. Generated compile references stay under obj and are not runtime dependencies.
