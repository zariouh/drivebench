# Connection Hub V2.4

Android 0.3.43/code 46. Isolated branch `fix/connection-hub-v24-refinement`. Rollback reference is V2.3 Android 0.3.42/code 45, commit `6d3dcd66657277e2cb8add2dfd90dd841d421912`. Preview application ID and signer are the same. A data-preserving rollback needs a same-signer rebuild of the prior source with a higher version code.

Rows measure their content with 4 dp vertical insets and 48 dp controls. The reconnect area and chevron still use the original callbacks, and the menu still has a separate hit target. The row can grow when text wraps. The action rail uses 4 dp gaps. The primary buttons share one icon/label foreground state list. The QR glyph is drawn as a vector path with three finder squares, and Scan width is 192 dp at 1× font scale with font and width constraints. The shared icon/label center, outer shell and device/action divider remain as in V2.3.

Tested with the recorder off. The completion report contains final build, focused and full regression test results, measured or specified dimensions, and emulator capture status. Android connection, trusted storage, discovery and input code and Windows source are outside this change.
