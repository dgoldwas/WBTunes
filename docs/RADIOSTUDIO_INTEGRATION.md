# RadioStudio integration contract, version 1

WBTunes exports the library identity, a version, the database path and a
database generation in the XML. The database records the absolute XML path
and library identity in `radiostudio_exports`. A consumer must validate both
sides and the generation before treating the XML as current. These local paths
are private and must never be returned to a remote client. After moving or
restoring a library, open WBTunes and export again; the new export registers
the current paths. A database backup includes the library identity and export
ID mappings. Restoring an old backup also restores its historical mappings and
receipts, so do not merge receipts from newer backups without reconciliation.

`export_track_ids` and `export_playlist_ids` map internal row IDs to unique
16-hex export IDs. Existing valid unique source IDs are retained where
possible. Other IDs are generated with a cryptographic random generator and
collision checking. Source IDs remain unchanged. Parent references use the
playlist mapping. Mappings are assigned in the export transaction and are
part of the database backup. They should not be reconstructed from truncated
GUIDs. Consumers migrating old selections must look up the source persistent
ID only when it identifies exactly one row in the registered database.

Each track in the Audiobooks or Voice Memos section carries a `WBTunes Section`
string, `audiobook` or `voice-memo`. Music tracks have no such key, so exports
from older versions read as all music. Consumers should keep sectioned tracks
out of music features but still deliver them in playlists that contain them.
The key needs no new integration version: older consumers ignore it.

The `radiostudio-event` CLI operation takes the database and registered XML
paths as arguments and a JSON event on standard input. It validates the library
and commits the event and its idempotency receipt together. Retrying the same
event returns the original result; a reused event ID with different contents
fails. The CLI exports the library after the transaction, including evaluated
smart playlists. If the export fails after commit, retrying is safe and retries
the export without applying the event again. The generation changes when the
tracks, playlists or membership the XML lists change, including a new random
selection for a limited smart playlist, so clients can detect a stale export.
Play counts, skips and play dates don't change it, and WBTunes doesn't rewrite
the XML after every song: between exports the XML's play statistics, and the
membership of smart playlists whose rules depend on them, can lag the database.
Applying listening events always exports, so a play sync leaves a current XML.
