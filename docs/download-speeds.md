# Download speeds

Files over 1 MB are compressed by the robot (`nice gzip -1`). Measured on a real Systemcore, 3 logs at the same time:

| | SFTP | Compressed |
|---|---|---|
| Ethernet through the radio (100 Mb/s), `.wpilog` | 12 MB/s | 87 MB/s |
| Ethernet through the radio (100 Mb/s), `.hoot` | 12 MB/s | 15 to 19 MB/s |
| Wi-Fi of the Systemcore (next to it), `.wpilog` | 9 MB/s | 84 MB/s |
| Wi-Fi of the Systemcore (next to it), `.hoot` | 9 MB/s | 13 MB/s |
| USB cable (USB 2.0), `.wpilog` | 11 MB/s | 72 to 84 MB/s |
| USB cable (USB 2.0), `.hoot` | 19 MB/s | 15 to 16 MB/s |

Hoot logs only become 1.7 times smaller, and one core compresses 8 to 11 MB/s of them. So a single one is slower than
with SFTP (3 times over USB: 23 MB/s). They are compressed anyway, because it helps the long downloads: many logs over
the radio or the Wi-Fi.
