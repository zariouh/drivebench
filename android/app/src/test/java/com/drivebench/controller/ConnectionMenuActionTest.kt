package com.drivebench.controller

import com.drivebench.controller.ConnectionMenuAction.*
import org.junit.Assert.assertEquals
import org.junit.Test

class ConnectionMenuActionTest {
    @Test fun refreshReusesOnlyTheActionsForTheCurrentState() {
        val view = LinkView()
        val first = ConnectionMenuAction.available(view, false)
        org.junit.Assert.assertSame(first, ConnectionMenuAction.available(view.copy(reason = "Changed"), false))
        org.junit.Assert.assertNotSame(first, ConnectionMenuAction.available(view, true))
    }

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
            assertEquals(listOf(DETAILS, DISCONNECT), ConnectionMenuAction.available(view, true))
        }
    }
}
