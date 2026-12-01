# Security Policy

## Supported versions

Only the **latest release** of DeviceMaster gets security fixes. The app checks for updates on launch, so a
fix ships as a new release and reaches users through the built-in updater.

| Version | Supported |
|---|---|
| Latest release | ✅ |
| Anything older | ❌ (please update) |

## Reporting a vulnerability

**Please don't open a public issue for a security problem.**

Report it privately through GitHub: go to the
[Security tab](https://github.com/elliot-borst/DeviceMaster/security) and click **Report a vulnerability**.
Only the maintainer can see the report.

Please include:
- what's affected (version, Windows or Linux/headless, which device family if relevant)
- steps to reproduce, or a proof of concept
- what an attacker could do with it

## What to expect

- An acknowledgement within **7 days**.
- An assessment and a plan for a fix as soon as the issue is confirmed.
- A fixed release, then a published GitHub Security Advisory crediting you (unless you'd rather stay anonymous).

This is a one-person hobby project, so please allow reasonable time before disclosing publicly. I aim for
**90 days at most**, and much less for anything serious.

## Scope

In scope:
- the DeviceMaster application and its installer (`DeviceMaster-Setup.exe`)
- the **update mechanism** (checking for, downloading and installing new releases)
- the headless/Linux build and its Docker image
- how it talks to devices over HID, WinUSB and serial, where a malicious or malformed device, file or
  network response could make it misbehave

Out of scope:
- vulnerabilities in the hardware vendors' own firmware or software (Corsair, Lian Li, Turzx); report those
  to the vendor
- issues that need an attacker to already have admin rights on the PC
