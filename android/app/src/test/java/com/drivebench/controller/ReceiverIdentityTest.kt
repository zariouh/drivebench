package com.drivebench.controller

import java.io.File
import java.security.MessageDigest
import java.security.cert.CertificateException
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import org.junit.Assert.fail
import org.junit.Assume.assumeNotNull
import org.junit.Test

class ReceiverIdentityTest {
    @Test fun windowsContinuity() {
        val path = System.getenv("DRIVEBENCH_PUBLIC_VECTORS")
        assumeNotNull(path)
        fun load(name: String) = File(path, "$name.der").inputStream().use {
            CertificateFactory.getInstance("X.509").generateCertificate(it) as X509Certificate
        }
        fun hash(cert: X509Certificate) = MessageDigest.getInstance("SHA-256")
            .digest(cert.encoded).joinToString("") { "%02x".format(it) }
        fun reject(cert: X509Certificate, pin: String) {
            try { ReceiverIdentity.verify(cert, pin); fail("Accepted invalid peer") }
            catch (_: CertificateException) { }
        }
        val anchor = load("anchor")
        val leaf = load("leaf")
        val fake = load("fake")
        ReceiverIdentity.verify(leaf, hash(leaf))
        ReceiverIdentity.verify(leaf, hash(anchor))
        reject(anchor, hash(anchor))
        reject(fake, hash(anchor))
        reject(leaf, hash(fake))
    }
}
