package com.ryn.aispeed.ui

import android.os.SystemClock
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ryn.aispeed.core.database.DownloadEntity

private val ACTIVE = setOf("DOWNLOADING", "CONNECTING", "RETRYING", "QUEUED")

@Composable
fun DownloadsScreen(
    downloads: List<DownloadEntity>,
    onAddUrl: (String) -> Unit,
    onPause: (String) -> Unit,
    onResume: (String) -> Unit,
    onCancel: (String) -> Unit,
    onOpen: (DownloadEntity) -> Unit,
    onRemove: (DownloadEntity, Boolean) -> Unit
) {
    val str = LocalStrings.current
    var urlInput by remember { mutableStateOf("") }
    val tracker = remember { SpeedTracker() }
    val now = SystemClock.elapsedRealtime()
    val speeds = downloads.associate { it.id to tracker.update(it.id, it.downloadedBytes, now, it.status in ACTIVE) }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedTextField(
                value = urlInput,
                onValueChange = { urlInput = it },
                placeholder = { Text(str.dlUrlPlaceholder) },
                singleLine = true,
                modifier = Modifier.weight(1f)
            )
            Button(
                onClick = {
                    if (urlInput.isNotBlank()) {
                        onAddUrl(urlInput.trim())
                        urlInput = ""
                    }
                },
                colors = ButtonDefaults.buttonColors(containerColor = RynColors.Accent)
            ) { Text(str.dlAdd, color = RynColors.OnAccent, fontWeight = FontWeight.Bold) }
        }

        if (downloads.isEmpty()) {
            Text(str.dlEmpty, color = RynColors.Muted)
        }

        LazyColumn(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            items(downloads, key = { it.id }) { item ->
                DownloadCard(
                    item = item,
                    speedBps = speeds[item.id] ?: 0.0,
                    onPause = onPause,
                    onResume = onResume,
                    onCancel = onCancel,
                    onOpen = onOpen,
                    onRemove = onRemove
                )
            }
        }
    }
}

@Composable
private fun DownloadCard(
    item: DownloadEntity,
    speedBps: Double,
    onPause: (String) -> Unit,
    onResume: (String) -> Unit,
    onCancel: (String) -> Unit,
    onOpen: (DownloadEntity) -> Unit,
    onRemove: (DownloadEntity, Boolean) -> Unit
) {
    val str = LocalStrings.current
    val total = item.fileSize ?: 0L
    val done = if (item.status == "COMPLETED" && total > 0L) total else item.downloadedBytes
    val progress = if (total > 0L) (done.toFloat() / total.toFloat()).coerceIn(0f, 1f) else 0f
    val published = item.savePath.startsWith("content://")

    Card(
        colors = CardDefaults.cardColors(containerColor = RynColors.Card),
        shape = RoundedCornerShape(14.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Column(modifier = Modifier.padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
            Text(item.fileName, color = RynColors.Text, fontWeight = FontWeight.SemiBold)
            val sizeText = if (total > 0L) str.dlSizeProgress(Formatters.bytes(done), Formatters.bytes(total)) else Formatters.bytes(done)
            Text(
                "${str.dlStatus(item.status)} • ${(progress * 100f).toInt()}% • $sizeText",
                color = RynColors.Muted,
                fontSize = 13.sp
            )
            if (item.status == "DOWNLOADING") {
                val eta = if (speedBps > 0.0 && total > done) Formatters.eta((total - done) / speedBps) else "—"
                Text(
                    str.dlSpeedEta(Formatters.bytes(speedBps) + "/s", eta) + " • " + str.dlConnections(item.maxConnections),
                    color = RynColors.Accent,
                    fontSize = 13.sp
                )
            }
            LinearProgressIndicator(
                progress = { progress },
                color = RynColors.Accent,
                trackColor = Color(0xFF1F2937),
                modifier = Modifier.fillMaxWidth()
            )
            if (item.status == "COMPLETED") {
                Text(
                    if (published) str.dlSavedPublic else item.savePath,
                    color = RynColors.Muted,
                    fontSize = 12.sp
                )
            }
            if (item.status == "FAILED") {
                item.lastErrorMessage?.let { Text(it, color = RynColors.Danger, fontSize = 12.sp) }
            }
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                when (item.status) {
                    "DOWNLOADING", "CONNECTING", "RETRYING" ->
                        Button(onClick = { onPause(item.id) }) { Text(str.dlPause) }
                    "PAUSED", "FAILED" ->
                        Button(
                            onClick = { onResume(item.id) },
                            colors = ButtonDefaults.buttonColors(containerColor = RynColors.Accent)
                        ) { Text(str.dlResume, color = RynColors.OnAccent) }
                    "COMPLETED" ->
                        Button(
                            onClick = { onOpen(item) },
                            enabled = published,
                            colors = ButtonDefaults.buttonColors(containerColor = RynColors.Accent)
                        ) { Text(str.dlOpen, color = RynColors.OnAccent) }
                }
                if (item.status in ACTIVE || item.status == "PAUSED" || item.status == "FAILED") {
                    Button(
                        onClick = { onCancel(item.id) },
                        colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF7F1D1D))
                    ) { Text(str.dlCancel) }
                }
            }
            if (item.status == "COMPLETED" || item.status == "FAILED" || item.status == "CANCELED") {
                Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                    OutlinedButton(onClick = { onRemove(item, false) }) { Text(str.dlRemove, color = RynColors.Accent, fontSize = 12.sp) }
                    if (item.status == "COMPLETED") {
                        TextButton(onClick = { onRemove(item, true) }) { Text(str.dlDeleteFile, color = RynColors.Danger, fontSize = 12.sp) }
                    }
                }
            }
        }
    }
}
