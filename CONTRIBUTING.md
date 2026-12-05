# Contributing to Atalaya

Thanks for helping. Issues and pull requests are welcome in English or Spanish.

## Testing on your hardware

Atalaya has only been tested on one PC. The most useful contribution right now is trying it on hardware we do not have: **NVMe drives, HDDs, laptops (battery), ECC RAM, RAID, USB disks and Linux**. Open an issue with:

- the Atalaya version, and the Windows or Linux version;
- the kind of hardware (for example "Samsung NVMe, laptop with battery");
- what the app shows and what you expected.

**Do not paste serial numbers, WWN, UUID, GUID, MAC addresses or user names.** Remove them from logs, screenshots and `smartctl` output first.

## Code changes

1. Open an issue to explain the problem or proposal.
2. Create a branch and add tests for every new or changed rule.
3. Check that `dotnet build -c Release` and `dotnet test -c Release` finish without errors or warnings.
4. Open a pull request and say which hardware you tested it on, without identifiers.

Every contribution must follow these rules:

- A failed reading can never show OK.
- Test data cannot contain real identifiers or personal data.
- No drivers from Microsoft's vulnerable driver blocklist, and no commands sent from the app to the hardware.

## Security issues

Do not open a public issue. See [SECURITY.md](SECURITY.md).
