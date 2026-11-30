package com.drivebench.controller

import com.drivebench.controller.ConnectionMenuAction.*
import org.junit.Assert.assertEquals
import org.junit.Test

class ConnectionMenuActionTest {
    @Test fun offlineOptionsExposeOnlyAvailablePairingActions() {
        for (stage in listOf(LinkStage.DISCONNECTED, LinkStage.FAILED)) {
            val view = LinkView(stage = stage)
            assertEquals(listOf(SCAN, PASTE, DETAILS), ConnectionMenuAction.available(view, false))
            assertEquals(listOf(RECONNECT, ADDRESS, FORGET, SCAN, PASTE, DETAILS), ConnectionMenuAction.available(view, true))
        }
    }

    @Test fun setupCanBeCancelledWithoutStartingAnotherPairing() {
        for (stage in listOf(LinkStage.FINDING_WIFI, LinkStage.CONNECTING, LinkStage.SECURING, LinkStage.APPROVAL)) {
            assertEquals(listOf(DETAILS, CANCEL), ConnectionMenuAction.available(LinkView(stage = stage), true))
        }
    }

    @Test fun connectedAndRecoveringSessionsUseAcknowledgedDisconnect() {
        for (phase in DrivePhase.entries) {
            val view = LinkView(connected = true, stage = LinkStage.READY, phase = phase)
            val controls = when {
                phase.hasIntent -> listOf(STOP_CONTROLS)
                phase == DrivePhase.PAUSED -> listOf(RESUME_CONTROLS)
                else -> emptyList()
            }
            assertEquals(listOf(DETAILS) + controls + DISCONNECT, ConnectionMenuAction.available(view, true))
        }
    }
}
