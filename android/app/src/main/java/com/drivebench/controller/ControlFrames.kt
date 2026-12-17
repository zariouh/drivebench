package com.drivebench.controller

import java.io.DataInputStream
import java.io.DataOutputStream
import java.nio.ByteBuffer
import java.nio.CharBuffer
import java.nio.charset.CodingErrorAction
import org.json.JSONObject

/** The TLS control loop owns the framing storage for the lifetime of the connection. */
internal class ControlFrames(private val input: DataInputStream, private val output: DataOutputStream) {
    private val bytes = ByteArray(2 + 4096) // reserve the length prefix for a single TLS write
    private val buffer = ByteBuffer.wrap(bytes)
    private val utf8 = Charsets.UTF_8.newEncoder()
        .onMalformedInput(CodingErrorAction.REPLACE)
        .onUnmappableCharacter(CodingErrorAction.REPLACE)

    fun read(): JSONObject = JSONObject(readText())

    internal fun readText(): String {
        val length = input.readUnsignedShort()
        require(length in 2..4096)
        try {
            input.readFully(bytes, 0, length)
            return String(bytes, 0, length, Charsets.UTF_8)
        } finally { bytes.fill(0, 0, length) }
    }

    fun write(value: JSONObject) = writeText(value.toString())

    internal fun writeText(text: String) {
        buffer.clear()
        buffer.position(2)
        utf8.reset()
        try {
            require(utf8.encode(CharBuffer.wrap(text), buffer, true).isUnderflow)
            require(utf8.flush(buffer).isUnderflow)
            val length = buffer.position() - 2
            require(length in 2..4096)
            buffer.putShort(0, length.toShort())
            output.write(bytes, 0, buffer.position())
            output.flush()
        } finally { bytes.fill(0, 0, buffer.position()) }
    }
}
