package com.ryn.aispeed.ui

import android.app.Activity
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.net.VpnService
import android.provider.OpenableColumns
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.ryn.aispeed.feature.vpn.CountryCatalog
import com.ryn.aispeed.feature.vpn.VpnProfile
import com.ryn.aispeed.feature.vpn.VpnUiState
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

private const val MAX_CONFIG_BYTES = 20_000
private const val MAX_ZIP_ENTRIES = 200

private fun readLimited(input: java.io.InputStream, limit: Int): ByteArray {
    val out = java.io.ByteArrayOutputStream()
    val buffer = ByteArray(8 * 1024)
    var total = 0
    while (true) {
        val n = input.read(buffer)
        if (n == -1) break
        total += n
        require(total <= limit) { "الملف كبير جداً ليكون إعداد WireGuard" }
        out.write(buffer, 0, n)
    }
    return out.toByteArray()
}

/** One .conf file -> one entry; one .zip -> every .conf inside (zip entries are only read in memory, never extracted). */
private fun readImportedFiles(context: Context, uri: Uri): List<Pair<String, String>> {
    val name = context.contentResolver
        .query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)
        ?.use { cursor -> if (cursor.moveToFirst()) cursor.getString(0) else null }
        ?: "server"
    val stream = context.contentResolver.openInputStream(uri)
        ?: throw IllegalArgumentException("تعذّر قراءة الملف")
    stream.use { input ->
        if (!name.endsWith(".zip", ignoreCase = true)) {
            return listOf(name to String(readLimited(input, MAX_CONFIG_BYTES), Charsets.UTF_8))
        }
        val result = mutableListOf<Pair<String, String>>()
        java.util.zip.ZipInputStream(input).use { zip ->
            var entry = zip.nextEntry
            var seen = 0
            while (entry != null && seen < MAX_ZIP_ENTRIES) {
                seen++
                if (!entry.isDirectory && entry.name.endsWith(".conf", ignoreCase = true)) {
                    try {
                        result.add(entry.name.substringAfterLast('/') to String(readLimited(zip, MAX_CONFIG_BYTES), Charsets.UTF_8))
                    } catch (e: IllegalArgumentException) {
                        // an oversized entry is skipped; the remaining servers are still imported
                    }
                }
                entry = zip.nextEntry
            }
        }
        require(result.isNotEmpty()) { "لا يوجد ملف .conf داخل الـzip" }
        return result
    }
}

private fun readImportedFile(context: Context, uri: Uri): Pair<String, String> {
    val name = context.contentResolver
        .query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)
        ?.use { cursor -> if (cursor.moveToFirst()) cursor.getString(0) else null }
        ?: "server"
    val bytes = context.contentResolver.openInputStream(uri)?.use { it.readBytes() }
        ?: throw IllegalArgumentException("تعذّر قراءة الملف")
    require(bytes.size <= MAX_CONFIG_BYTES) { "الملف كبير جداً ليكون إعداد WireGuard" }
    return name to String(bytes, Charsets.UTF_8)
}

@Composable
fun VpnScreen() {
    val str = LocalStrings.current
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val stack = remember { VpnRuntime.get(context) }
    val state by stack.controller.state.collectAsState()
    var profiles by remember { mutableStateOf(stack.store.list()) }
    var expandedCountry by remember { mutableStateOf<String?>(null) }
    var message by remember { mutableStateOf<String?>(null) }
    var pendingAction by remember { mutableStateOf<(() -> Unit)?>(null) }

    val permissionLauncher = rememberLauncherForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
        val action = pendingAction
        pendingAction = null
        if (result.resultCode == Activity.RESULT_OK) action?.invoke() else message = str.vpnPermissionDenied
    }

    fun withVpnPermission(action: () -> Unit) {
        val intent = VpnService.prepare(context)
        if (intent == null) {
            action()
        } else {
            pendingAction = action
            permissionLauncher.launch(intent)
        }
    }

    var showPaste by remember { mutableStateOf(false) }
    var pasteName by remember { mutableStateOf("server") }
    var pasteText by remember { mutableStateOf("") }

    val importLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { uris ->
        scope.launch {
            var imported = 0
            val errors = mutableListOf<String>()
            for (uri in uris) {
                try {
                    val files = withContext(Dispatchers.IO) { readImportedFiles(context, uri) }
                    for ((name, text) in files) {
                        try {
                            stack.store.importConfig(name, text)
                            imported++
                        } catch (e: IllegalArgumentException) {
                            errors.add("$name: ${e.message ?: "ملف غير صالح"}")
                        }
                    }
                } catch (ce: CancellationException) {
                    throw ce
                } catch (e: Exception) {
                    errors.add(e.message ?: "ملف غير صالح")
                }
            }
            profiles = stack.store.list()
            message = when {
                errors.isEmpty() -> str.vpnImported(imported)
                imported == 0 -> str.vpnImportFailed(errors.first())
                else -> str.vpnImportPartial(imported, errors.size, errors.first())
            }
        }
    }

    if (showPaste) {
        AlertDialog(
            onDismissRequest = { showPaste = false },
            title = { Text(str.vpnPasteTitle) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    OutlinedTextField(
                        value = pasteName,
                        onValueChange = { pasteName = it },
                        label = { Text(str.vpnPasteNameLabel) },
                        singleLine = true
                    )
                    OutlinedTextField(
                        value = pasteText,
                        onValueChange = { pasteText = it },
                        label = { Text(str.vpnPasteBodyLabel) },
                        minLines = 4,
                        maxLines = 8
                    )
                }
            },
            confirmButton = {
                TextButton(onClick = {
                    try {
                        stack.store.importConfig(pasteName.ifBlank { "server" }, pasteText)
                        profiles = stack.store.list()
                        message = str.vpnImported(1)
                        showPaste = false
                    } catch (e: IllegalArgumentException) {
                        message = str.vpnImportFailed(e.message ?: "?")
                    }
                }) { Text(str.vpnPasteImport) }
            },
            dismissButton = { TextButton(onClick = { showPaste = false }) { Text(str.cancel) } }
        )
    }

    val countries = profiles.groupBy { it.countryCode }.toList().sortedBy { CountryCatalog.nameAr(it.first) }
    val connected = state is VpnUiState.Connected
    val connecting = state is VpnUiState.Connecting

    LazyColumn(
        modifier = Modifier
            .fillMaxSize()
            .padding(horizontal = 16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        item { Spacer(Modifier.height(8.dp)) }

        // ---- Status hero (Proton-style) ----
        item {
            val (title, subtitle, color) = when (val s = state) {
                is VpnUiState.Connected -> Triple(
                    str.vpnProtected,
                    "${CountryCatalog.flagEmoji(s.countryCode)} ${s.name}  •  IP: ${s.ip ?: "—"}",
                    RynColors.Accent
                )
                is VpnUiState.Connecting -> Triple(str.vpnConnectingTitle, s.label, RynColors.Warn)
                is VpnUiState.Failed -> Triple(str.vpnFailedTitle, s.message, RynColors.Danger)
                VpnUiState.Disconnected -> Triple(str.vpnUnprotected, str.vpnUnprotectedSub, RynColors.Danger)
            }
            Card(
                colors = CardDefaults.cardColors(containerColor = RynColors.Card),
                shape = RoundedCornerShape(24.dp),
                modifier = Modifier.fillMaxWidth()
            ) {
                Column(
                    modifier = Modifier
                        .fillMaxWidth()
                        .padding(20.dp),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Box(
                        modifier = Modifier
                            .size(96.dp)
                            .clip(CircleShape)
                            .background(color.copy(alpha = 0.18f)),
                        contentAlignment = Alignment.Center
                    ) {
                        Text(if (connected) "🔒" else "🔓", fontSize = 40.sp)
                    }
                    Text(title, color = color, fontSize = 26.sp, fontWeight = FontWeight.Bold)
                    Text(subtitle, color = RynColors.Muted)
                    val s = state
                    if (s is VpnUiState.Connected) {
                        val exit = s.exitCountry?.let { "${CountryCatalog.flagEmoji(it)} ${CountryCatalog.nameAr(it)}" } ?: "—"
                        Text(str.vpnExit(exit, s.latencyMs ?: 0L), color = RynColors.Text)
                        s.warning?.let { Text(it, color = RynColors.Warn) }
                    }
                }
            }
        }

        // ---- Quick connect / disconnect ----
        item {
            Button(
                onClick = {
                    if (connected) {
                        scope.launch { stack.controller.disconnect() }
                    } else if (profiles.isEmpty()) {
                        message = str.vpnAddFirst
                    } else {
                        withVpnPermission { scope.launch { stack.controller.connectAuto(profiles) } }
                    }
                },
                enabled = !connecting,
                shape = RoundedCornerShape(16.dp),
                colors = ButtonDefaults.buttonColors(containerColor = if (connected) RynColors.Danger else RynColors.Accent),
                modifier = Modifier
                    .fillMaxWidth()
                    .height(56.dp)
            ) {
                Text(
                    text = when {
                        connecting -> str.vpnConnectingBtn
                        connected -> str.vpnDisconnect
                        else -> str.vpnQuickConnect
                    },
                    color = if (connected) Color.White else RynColors.OnAccent,
                    fontWeight = FontWeight.Bold,
                    fontSize = 17.sp
                )
            }
        }

        message?.let { msg ->
            item { Text(msg, color = RynColors.Warn) }
        }

        // ---- Countries ----
        item {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Text(str.vpnCountries(countries.size), color = RynColors.Text, fontWeight = FontWeight.Bold, fontSize = 18.sp)
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    OutlinedButton(
                        onClick = {
                            val clip = context.getSystemService(android.content.ClipboardManager::class.java)
                                ?.primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.text?.toString().orEmpty()
                            pasteText = if (clip.contains("[Interface]")) clip else ""
                            showPaste = true
                        }
                    ) { Text(str.vpnPasteConfig, color = RynColors.Accent) }
                    OutlinedButton(onClick = { importLauncher.launch(arrayOf("*/*")) }) {
                        Text(str.vpnAddServer, color = RynColors.Accent)
                    }
                }
            }
        }

        if (countries.isEmpty()) {
            item {
                Card(colors = CardDefaults.cardColors(containerColor = RynColors.Card), modifier = Modifier.fillMaxWidth()) {
                    Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        Text(str.vpnEmptyTitle, color = RynColors.Text, fontWeight = FontWeight.Bold)
                        Text(
                            str.vpnEmptyBody,
                            color = RynColors.Muted
                        )
                    }
                }
            }
        }

        items(countries) { (code, servers) ->
            CountryCard(
                code = code,
                servers = servers,
                expanded = expandedCountry == code,
                busy = connecting,
                onToggle = { expandedCountry = if (expandedCountry == code) null else code },
                onConnect = { profile ->
                    withVpnPermission { scope.launch { stack.controller.connect(profile) } }
                },
                onDelete = { profile ->
                    stack.store.delete(profile.id)
                    profiles = stack.store.list()
                }
            )
        }

        // ---- Kill switch ----
        item {
            Card(colors = CardDefaults.cardColors(containerColor = RynColors.Card), modifier = Modifier.fillMaxWidth()) {
                Column(modifier = Modifier.padding(16.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text(str.vpnKillTitle, color = RynColors.Text, fontWeight = FontWeight.Bold)
                    Text(
                        str.vpnKillBody,
                        color = RynColors.Muted
                    )
                    OutlinedButton(
                        onClick = { context.startActivity(Intent(Settings.ACTION_VPN_SETTINGS)) },
                        modifier = Modifier.fillMaxWidth()
                    ) { Text(str.vpnKillButton, color = RynColors.Accent) }
                }
            }
        }

        item { Spacer(Modifier.height(16.dp)) }
    }
}

@Composable
private fun CountryCard(
    code: String,
    servers: List<VpnProfile>,
    expanded: Boolean,
    busy: Boolean,
    onToggle: () -> Unit,
    onConnect: (VpnProfile) -> Unit,
    onDelete: (VpnProfile) -> Unit
) {
    val str = LocalStrings.current
    Card(
        colors = CardDefaults.cardColors(containerColor = RynColors.Card),
        shape = RoundedCornerShape(16.dp),
        modifier = Modifier.fillMaxWidth()
    ) {
        Column {
            Row(
                modifier = Modifier
                    .fillMaxWidth()
                    .clickable { onToggle() }
                    .padding(14.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp)
            ) {
                Text(CountryCatalog.flagEmoji(code), fontSize = 28.sp)
                Column(modifier = Modifier.weight(1f)) {
                    Text(CountryCatalog.nameAr(code), color = RynColors.Text, fontWeight = FontWeight.SemiBold)
                    Text(str.vpnServersCount(servers.size), color = RynColors.Muted, fontSize = 13.sp)
                }
                Button(
                    onClick = { onConnect(servers.first()) },
                    enabled = !busy,
                    colors = ButtonDefaults.buttonColors(containerColor = RynColors.Accent)
                ) { Text(str.vpnConnect, color = RynColors.OnAccent, fontWeight = FontWeight.Bold) }
                Text(if (expanded) "⌃" else "⌄", color = RynColors.Muted, fontSize = 20.sp)
            }
            if (expanded) {
                servers.forEach { server ->
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(RynColors.CardHigh)
                            .padding(horizontal = 14.dp, vertical = 8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(server.name, color = RynColors.Text)
                            Text(
                                server.endpoint + if (server.fullTunnel) "" else "  •  split-tunnel",
                                color = RynColors.Muted,
                                fontSize = 12.sp
                            )
                        }
                        TextButton(onClick = { onConnect(server) }, enabled = !busy) {
                            Text(str.vpnConnect, color = RynColors.Accent)
                        }
                        TextButton(onClick = { onDelete(server) }) {
                            Text(str.vpnDelete, color = RynColors.Danger)
                        }
                    }
                }
            }
        }
    }
}
