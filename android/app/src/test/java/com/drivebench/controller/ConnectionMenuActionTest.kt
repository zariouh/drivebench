package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test

class ConnectionMenuActionTest {
    @Test fun offlineHasNoSessionAction() {
        for (stage in listOf(LinkStage.DISCONNECTED, LinkStage.FAILED))
            assertNull(ConnectionMenuAction.sessionAction(LinkView(stage = stage)))
    }

    @Test fun setupCanBeCancelledWithoutStartingAnotherPairing() {
        for (stage in listOf(LinkStage.FINDING_WIFI, LinkStage.CONNECTING, LinkStage.SECURING, LinkStage.APPROVAL))
            assertEquals(ConnectionMenuAction.CANCEL, ConnectionMenuAction.sessionAction(LinkView(stage = stage)))
    }

    @Test fun connectedAndRecoveringSessionsUseAcknowledgedDisconnect() {
        for (phase in DrivePhase.entries) {
            val view = LinkView(connected = true, stage = LinkStage.READY, phase = phase)
            assertEquals(ConnectionMenuAction.DISCONNECT, ConnectionMenuAction.sessionAction(view))
        }
    }
}
