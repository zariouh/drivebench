# Connection Hub V2.5

Android preview 0.3.44/code 47. Isolated branch `fix/connection-hub-v25-geometry` from V2.4 commit `ecc67e24c1297d010bd9991ab0cdae859783fef5`. Same preview ID and development signer. The V2.4 source and APK remain the rollback point.

The Activity passes measured control-pad bounds on opening and on pad layout changes. The Hub uses the safe system insets and grows the existing bottom-anchored shell only as far as needed to cover both pad edges and the rounded top corners. Every page uses the same computation. Close is a 48 dp overlay 8 dp from the top and trailing edge. The approved inner controls retain their sizing.

Row status uses existing observations. A currently advertised compatible service can be Available. Connected requires an authenticated session for that saved identity. Discovery or connection progress can be Checking. An absent advertisement or failed connection cannot establish peer unavailability. Unknown rows stay retryable by saved address. See verification for screenshot and build results.
