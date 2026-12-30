# 0011: Qualify SecretSharingDotNet 1.1.0 for recovery-key shares

Status: Superseded by ADR 0016. Accepted, with the integration obligations recorded below; the share scheme, the library and `bp-recovery` are removed.

## Context

The recovery key is the last resort when the platform is gone. Its 4096-bit RSA private key is split into Shamir shares by hand-written field arithmetic in `backup-backend/src/core/encryption/ShamirSecretSharing.cs`. Ticket #846, under the parent spec #843 (decision D11), qualifies SecretSharingDotNet 1.1.0 before the recovery work continues. This record contains the checked criteria and the recommendation. It changes no production code.

## Candidate

| Item | Value |
|---|---|
| Package | SecretSharingDotNet 1.1.0 |
| NuGet publish date | 2026-09-26 |
| Source | https://github.com/shinji-san/SecretSharingDotNet, tag v1.1.0, commit bb0405a2bc954dc5a1c9fa77611e9969902cee1e |
| License | MIT |
| Targets in the package | net472, net48, net481, netstandard2.0, netstandard2.1, net8.0, net9.0, net10.0 |

## Method

A scratch .NET 10 console project under `/tmp` referenced the NuGet package and exercised the public API. It used `SecretSplitter<BigInteger>` with `SecretReconstructor<BigInteger>` and `ExtendedEuclideanAlgorithm<BigInteger>`, plus one run with `SecureBigInteger` and `FixedIterationSecretReconstructor<SecureBigInteger>`. It generated fresh RSA-4096 keys with `RSA.Create(4096)`, exported PKCS#8, split and reconstructed every tested subset, and compared bytes exactly. Nothing from the harness is committed.

## Criteria

| Criterion | Result | Evidence |
|---|---|---|
| Maintained with recurring releases | Met | Releases 0.12.0 (2024-11-17), 0.13.0 (2025-11-16), 0.14.0 (2025-12-25), 1.0.1 (2026-08-24), 1.1.0 (2026-09-26), 1.2.0 (2026-11-19). Repository pushed 2026-12-16, not archived, 5 open issues, 5 contributors. 50 stars and 14 forks are not independent review and not widespread adoption. |
| License compatible with AGPL distribution, notices retained | Met | MIT. AGPL-3.0 distribution can include an MIT component. The NuGet package ships no license file, so the integration must reproduce the upstream MIT copyright and permission notice. |
| Supported .NET target | Met | The package contains `lib/net10.0`, and this repository targets net10.0. |
| No custom field arithmetic left in this repository | Deferred to 12 | This ticket changes no code. Accepting the library means ticket 12 deletes `ShamirSecretSharing.cs` rather than keeping it behind a flag. |
| 4096-bit RSA PKCS#8 secret, or a documented safe way to split it | Met | A 2373-byte RSA-4096 PKCS#8 key round-tripped byte for byte. All 30 three-share subsets of a 3-of-5 split across 3 fresh keys matched, as did 2-of-3 and 5-of-5. The security level is auto-raised to the 19937 Mersenne exponent. Split took about 1 ms and reconstruction about 4 ms with the `BigInteger` backend. |
| Threshold and share counts | Met for splitting, not enforced on reconstruction | Splitting accepts 2 <= threshold <= shares <= 1,000,000 (and shares below the field size), tested with 2-of-2, 3-of-255, 255-of-255, 2-of-300 and 2-of-1000. It rejects threshold 1, threshold 0, threshold greater than shares, negative threshold, zero shares and 1,000,001 shares. Shares carry no threshold, so reconstruction with 2 shares of a 3-of-5 set returned an 11-byte wrong secret with no exception. The kit must enforce the threshold from its file names and verify the key identity. |
| Byte-for-byte round trips with a real RSA-4096 PKCS#8 key and binary edge cases | Met | Besides the RSA key, these matched exactly: leading zero bytes, two leading zeros, a 0x80 high bit, single-byte 0x01, 0x7F and 0xFF, all-0xFF, middle zeros and a trailing zero. The trailing termination byte preserves the original length, including leading and trailing zeros. |
| Explicit format versioning | Not provided by the library | Share text is `INDEX-VALUE` or `INDEX-VALUE-LEVEL` in hexadecimal. There is no version field, and the default Legacy format silently drops the recorded security level. The `ShareFormat` enum names two forms but does not version the serialized text. The kit must wrap the library text in its own version marker before writing a share file. |
| Threshold validation | Met when splitting, not when reconstructing | See the threshold row above. The kit knows N-of-M from the share file names and must refuse fewer than M distinct shares before calling the library. |
| Public key identity verification | Not provided by the library, supplied by the ceremony | The library returns secret bytes and has no key notion. The ceremony can import them as PKCS#8 RSA and compare the SPKI-derived key id. Insufficient shares, a corrupted share and mixed ceremonies all failed RSA import in the harness. The library documents no share integrity, so this check is mandatory: a tampered share can otherwise reconstruct a wrong secret silently. |

## Decision

Recommendation: accept SecretSharingDotNet 1.1.0 for the recovery kit. It meets the cryptographic requirements: a supported net10.0 target, an AGPL-compatible MIT license, exact RSA-4096 PKCS#8 round trips across every tested subset, binary edge cases, and validated thresholds when splitting.

The library alone does not provide three ceremony requirements: explicit format versioning, threshold enforcement during reconstruction, and public key identity verification. They are supplied by the recovery kit around the library's supported text and reconstruction API, and decision D12 of #843 already requires the identity self-check. The integration conditions are:

- Write a versioned envelope around the library share text, for example a `BPSHARE2:` prefix plus the Extended `INDEX-VALUE-LEVEL` form, and refuse any other version.
- Enforce N-of-M from the share file names and require M distinct shares before reconstruction.
- After reconstruction, import the result as PKCS#8 RSA and compare its key id with the recorded public key before any artifact is opened.
- Keep the MIT copyright and permission notice in the distributed third-party notices.

If the owner considers any of those conditions part of the candidate rather than the integration, the candidate is rejected for that criterion. This record does not claim independent review or widespread adoption.

## Notes

- The `BigInteger` backend is not constant time. The `SecureBigInteger` backend with `FixedIterationSecretReconstructor` is available and round-tripped the same RSA-4096 key, but took about 651 ms to split and about 197 s to reconstruct 3-of-5 on this machine. That cost is acceptable for an offline recovery ceremony and slow for routine drills.
- Reconstruction without a recorded security level derives the field from the share values. The kit should always persist the level and never rely on that compatibility path.
- A recorded security level is not authenticated. The key identity check, not the level, is the integrity gate.
