RAR, RAR5, solid RAR and 7z regression fixtures from SharpCompress:
https://github.com/adamhathcock/sharpcompress/tree/b6cc95af73950c914e0c6ce7ea3511528ede1121/tests/TestArchives/Archives

Files are test data only and are not included in the application output.
The upstream MIT licence is reproduced in the application's ThirdPartyNotices.txt.

Encrypted RAR fixtures (password: test) are from the same upstream project:
https://github.com/adamhathcock/sharpcompress/tree/e4193af83b6ec8bdd5fb4f6ebffc2315dd3fc626/tests/TestArchives/Archives

Password.* ZIP and 7z fixtures were generated locally with 7-Zip 25.01 and
password me-test. They contain one.txt (Password-protected archive test content.)
and two.txt (Second file for selected and solid extraction.). ZIP variants cover
ZipCrypto and AES-256; 7z variants cover normal compression, encrypted headers
and stored data (to verify checksum rejection of same-length wrong decryption).
Password.Mixed.zip has an unencrypted one.txt and AES-encrypted two.txt, to check
that retry/cancel preserves files already completed and accurate result counts.
