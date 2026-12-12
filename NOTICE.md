# Notices

Apple TV to Crestron IP Plugin is MIT licensed (see `LICENSE`). It uses or draws on the following.

| Project | Licence | How it is used |
| --- | --- | --- |
| [BouncyCastle C#](https://github.com/bcgit/bc-csharp) (`BouncyCastle.Cryptography`) | MIT | ChaCha20-Poly1305, X25519 and Ed25519, shipped with the module |
| [pyatv](https://github.com/postlund/pyatv) | MIT | Protocol reference; generates the test data |
| [srptools](https://github.com/idlesign/srptools) | MIT | SRP reference; generates the SRP test data |
| [ILRepack](https://github.com/gluck/il-repack) | Apache-2.0 | Build tool only: merges the module's assemblies into one; not shipped |
| [Q-SYS Apple TV IP plugin](https://github.com/Yara162/Q-SYS-Apple-TV-IP) | MIT | The plugin this is ported from; test data in `tests/vectors/` is exported from it |

Apple TV is a trademark of Apple Inc. This plugin is not made, endorsed or supported by Apple.
