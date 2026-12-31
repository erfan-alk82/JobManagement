# Security policy

Security fixes are made in the latest version on [NuGet](https://www.nuget.org/packages/JobManagement).

Please do not open a public issue for a vulnerability. Use
[Report a vulnerability](https://github.com/erfan-alk82/JobManagement/security/advisories/new) instead, and include the
version, the impact and steps to reproduce it. You can expect a first answer within a week.

Things to know when using the library:

- Payload bodies, tags and error details (including exception messages) are passed to your `IJobStore` as they are.
  Do not put secrets in them unless your store encrypts its data.
- Payloads are deserialized by your handlers. Treat them as untrusted if others can write to your store.
