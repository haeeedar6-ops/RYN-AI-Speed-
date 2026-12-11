package com.ryn.aispeed

import android.content.ContentValues
import android.content.Context
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import java.io.File

/**
 * Android 11+ hides an app's own folder (Android/data) from file managers, so a finished download would look
 * "missing". We publish it into the shared Downloads collection instead (no storage permission needed).
 */
object PublicStorage {
    /** Returns the content:// URI of the published copy, or null if it could not be published. */
    fun publishToDownloads(context: Context, source: File, displayName: String, mimeType: String?, category: String): String? {
        if (Build.VERSION.SDK_INT < 29 || !source.exists()) return null
        val resolver = context.contentResolver
        val values = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, displayName)
            put(MediaStore.MediaColumns.MIME_TYPE, mimeType ?: "application/octet-stream")
            put(
                MediaStore.MediaColumns.RELATIVE_PATH,
                Environment.DIRECTORY_DOWNLOADS + "/RYN-AI-Speed/" + category.lowercase()
            )
            put(MediaStore.MediaColumns.IS_PENDING, 1)
        }
        val uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: return null
        return try {
            val out = resolver.openOutputStream(uri) ?: throw java.io.IOException("No output stream")
            out.use { target -> source.inputStream().use { it.copyTo(target, 256 * 1024) } }
            val done = ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }
            resolver.update(uri, done, null, null)
            uri.toString()
        } catch (e: Exception) {
            runCatching { resolver.delete(uri, null, null) }
            null
        }
    }

    /** Deletes a published file (content:// URI) or a private file path. */
    fun delete(context: Context, location: String) {
        if (location.startsWith("content://")) {
            runCatching { context.contentResolver.delete(Uri.parse(location), null, null) }
        } else {
            runCatching { File(location).delete() }
        }
    }
}
