package app.trey.ui

import android.content.ContentResolver
import android.net.Uri
import android.os.CancellationSignal
import android.util.LruCache
import android.util.Size
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlin.coroutines.resume

@OptIn(ExperimentalCoroutinesApi::class)
object Thumbs {
    private val pool = CoroutineScope(Dispatchers.IO.limitedParallelism(4))
    private val cache = object : LruCache<String, ImageBitmap>((Runtime.getRuntime().maxMemory() / 6).toInt()) {
        override fun sizeOf(key: String, value: ImageBitmap) = value.width * value.height * 4
    }

    fun key(uri: Uri, px: Int) = "$uri@$px"

    fun cached(key: String): ImageBitmap? = cache.get(key)

    suspend fun load(resolver: ContentResolver, uri: Uri, px: Int): ImageBitmap? {
        if (px <= 0) return null
        return suspendCancellableCoroutine { next ->
            val signal = CancellationSignal()
            val job = pool.launch {
                val image = runCatching {
                    resolver.loadThumbnail(uri, Size(px, px), signal).also { it.prepareToDraw() }.asImageBitmap()
                }.getOrNull()
                if (image != null) cache.put(key(uri, px), image)
                if (next.isActive) next.resume(image)
            }
            next.invokeOnCancellation {
                signal.cancel()
                job.cancel()
            }
        }
    }
}

/** A thumbnail cropped to its box, on a dark placeholder. [fallback] shows when there is no picture. */
@Composable
fun Thumb(uri: Uri?, px: Int, modifier: Modifier = Modifier, fallback: @Composable () -> Unit = {}) {
    val resolver = LocalContext.current.contentResolver
    val key = uri?.let { Thumbs.key(it, px) }
    val hit = remember(key) { key?.let(Thumbs::cached) }
    var image by remember(key) { mutableStateOf(hit) }
    val fade = remember(key) { Animatable(if (hit != null) 1f else 0f) }
    LaunchedEffect(key) {
        if (image == null && uri != null) {
            val loaded = Thumbs.load(resolver, uri, px)
            if (loaded != null) {
                image = loaded
                if (android.animation.ValueAnimator.areAnimatorsEnabled()) {
                    fade.animateTo(1f, tween(120, easing = FastOutSlowInEasing))
                } else fade.snapTo(1f)
            }
        }
    }
    Box(modifier.background(Fill1), contentAlignment = androidx.compose.ui.Alignment.Center) {
        val shown = image
        if (shown == null) fallback()
        else Image(
            shown, null,
            Modifier.matchParentSize().graphicsLayer { alpha = fade.value },
            contentScale = ContentScale.Crop,
        )
    }
}
