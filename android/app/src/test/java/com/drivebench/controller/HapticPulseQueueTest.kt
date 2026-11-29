package com.drivebench.controller

import org.junit.Assert.*
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit

class HapticPulseQueueTest {
    private var now=100L
    private val tasks=ArrayDeque<Runnable>()
    private var pulses=0
    private val queue=HapticPulseQueue({now},{tasks.addLast(it);true},{valid->if(valid()) pulses++})
    @Test fun requestNeverRunsTheMotorInlineAndPendingRequestsCoalesce() {
        repeat(100) { queue.request() }
        assertEquals(0,pulses);assertEquals(1,tasks.size)
        tasks.removeFirst().run();assertEquals(1,pulses);assertTrue(tasks.isEmpty())
    }
    @Test fun staleOrFutureDatedRequestsAreDropped() {
        queue.request();now=141;tasks.removeFirst().run();assertEquals(0,pulses)
        now=200;queue.request();now=199;tasks.removeFirst().run();assertEquals(0,pulses)
    }
    @Test fun cancellationInvalidatesQueuedPulsesAndDoesNotVibrate() {
        queue.request();queue.invalidate();tasks.removeFirst().run();assertEquals(0,pulses)
        queue.request();tasks.removeFirst().run();assertEquals(1,pulses)
    }
    @Test fun closeDiscardsPendingAndFutureRequests() {
        queue.request();queue.close();queue.request();tasks.removeFirst().run()
        assertEquals(0,pulses);assertTrue(tasks.isEmpty())
    }
    @Test fun rejectedAndThrowingPostsFailQuietlyAndCanRecover() {
        var mode=0
        val q=HapticPulseQueue({now},{task->when(mode) {0->false;1->throw IllegalStateException("no worker");else->{tasks.addLast(task);true}}},{pulses++})
        q.request();mode=1;q.request();assertEquals(0,pulses)
        mode=2;q.request();tasks.removeFirst().run();assertEquals(1,pulses)
    }
    @Test fun failingHardwareCallbackDoesNotKillTheQueueOrTheCaller() {
        var fail=true
        val q=HapticPulseQueue({now},{tasks.addLast(it);true},{if(fail)throw SecurityException("unavailable") else pulses++})
        q.request();tasks.removeFirst().run();assertEquals(0,pulses)
        fail=false;q.request();tasks.removeFirst().run();assertEquals(1,pulses)
    }
    @Test fun tokenCanBeRecheckedAfterASettingsQueryOrCancellation() {
        lateinit var q: HapticPulseQueue
        q=HapticPulseQueue({now},{tasks.addLast(it);true},{valid->
            assertTrue(valid());q.invalidate();assertFalse(valid())
            if(valid()) pulses++
        })
        q.request();tasks.removeFirst().run();assertEquals(0,pulses)
    }
    @Test fun aRequestDuringWorkerExecutionIsRescheduledRatherThanLost() {
        lateinit var q: HapticPulseQueue
        q=HapticPulseQueue({now},{tasks.addLast(it);true},{pulses++;if(pulses==1)q.request()})
        q.request();tasks.removeFirst().run();assertEquals(1,tasks.size)
        tasks.removeFirst().run();assertEquals(2,pulses);assertTrue(tasks.isEmpty())
    }
    @Test(timeout=3000) fun stalledMotorWorkerCannotBlockRequestsOrCancellation() {
        val worker=Executors.newSingleThreadExecutor()
        val entered=CountDownLatch(1);val release=CountDownLatch(1);val finished=CountDownLatch(1)
        val q=HapticPulseQueue({100L},{worker.execute(it);true},{
            entered.countDown()
            try { release.await(2,TimeUnit.SECONDS) } finally { finished.countDown() }
        })
        try {
            q.request();assertTrue(entered.await(1,TimeUnit.SECONDS))
            repeat(100) { q.request() };q.invalidate();q.close()
            assertEquals(1L,finished.count) // caller returned while hardware remained blocked
        } finally { release.countDown();worker.shutdown();worker.awaitTermination(1,TimeUnit.SECONDS) }
    }
}
