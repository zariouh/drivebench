# Release verification

## Before publication

Confirm the authorized target, exact baseline and candidate commit, branch status, versions, compatibility, release type and artifact inventory. Verify relevant tests and package/runtime configuration for the intended source. Keep credentials in the approved secret store; never include them in reports, archives, logs or commands shown to the user. Do not merge into an unauthorized branch or overwrite previous releases. Establish rollback using an intact prior build and compatible settings/data. Where migration is irreversible, require explicit approval and a recovery plan.

## After authorized publication

- Verify the release/tag resolves to the intended candidate, and the workflow run/jobs refer to the intended source and finished successfully. Check that required jobs were not skipped or reused from another source unexpectedly.
- Enumerate actual assets; check filenames, versions, sizes, signature or signing identity where applicable, runtime settings and SHA-256. Prefer downloading exact files and checking hashes and internal manifest/digests. A GitHub-reported digest is useful metadata, not an independently computed hash.
- Test the actual packaged entry point and expected lifecycle where feasible. Source-level tests and a dry-run executable are different from physical driver/game or device acceptance. Record both.
- Confirm direct links resolve under the real tag and that required reports, screenshots and other evidence are accessible. Do not return only ephemeral workspace paths or guess a filename. If a download/upload is blocked, report the actual restriction and offer a safe authorized transfer route; do not bypass network or permission controls.
- Confirm prior releases/branches remain as required. Do not describe a prerelease as stable or fully physically accepted if gates remain open.

## Deliverable

Provide versions, exact source revision, branch, build and publication workflow links, real release page and download links, checksum evidence, test summary, known limitations, and rollback instructions. State what was independently inspected, what was reported by another agent, and what remains unverified. Keep the final user-facing summary proportionate; attach the detailed report for larger work.
