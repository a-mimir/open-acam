package dev.openacam.ui

import android.graphics.Matrix
import android.graphics.SurfaceTexture
import android.os.Handler
import android.os.Looper
import android.view.Surface
import android.view.TextureView
import dev.openacam.camera.VideoSize
import dev.openacam.streaming.PhonePreview
import dev.openacam.streaming.PreviewInfo
import dev.openacam.streaming.PreviewTarget
import kotlin.math.min

/**
 * Shows the running stream on a [TextureView] through [PhonePreview] (screen mode "preview").
 *
 * Camera2 already rotates preview buffers to the device's natural orientation (and mirrors the front camera),
 * so the view only compensates the display rotation and keeps the aspect ratio.
 */
class PreviewBinder(private val view: TextureView) : TextureView.SurfaceTextureListener {

    private val mainHandler = Handler(Looper.getMainLooper())
    private var texture: SurfaceTexture? = null
    private var attached: Attached? = null
    private var info: PreviewInfo? = null

    /** A surface on [texture] offered to the camera. The texture is released once the camera let go of it. */
    private inner class Attached(val texture: SurfaceTexture, size: VideoSize) {
        var textureDestroyed = false
        val surface = Surface(texture)
        val target = PreviewTarget(surface, size) {
            mainHandler.post {
                surface.release()
                if (textureDestroyed) texture.release()
            }
        }
    }

    init {
        view.surfaceTextureListener = this
    }

    /** [info] with a size starts the preview, null stops it. */
    fun show(info: PreviewInfo?) {
        this.info = info
        update()
        view.post { resize() }
    }

    override fun onSurfaceTextureAvailable(surface: SurfaceTexture, width: Int, height: Int) {
        texture = surface
        update()
    }

    override fun onSurfaceTextureSizeChanged(surface: SurfaceTexture, width: Int, height: Int) = applyTransform()

    override fun onSurfaceTextureDestroyed(surface: SurfaceTexture): Boolean {
        texture = null
        val current = attached ?: return true
        attached = null
        // The camera may still be writing into it; the target releases the texture once it stopped.
        current.textureDestroyed = true
        PhonePreview.detach(current.target)
        return false
    }

    override fun onSurfaceTextureUpdated(surface: SurfaceTexture) = Unit

    private fun update() {
        val size = info?.size
        val current = attached
        if (current != null && (current.target.size != size || current.texture != texture)) {
            attached = null
            PhonePreview.detach(current.target)
        }
        val texture = texture ?: return
        if (size != null && attached == null) {
            texture.setDefaultBufferSize(size.width, size.height)
            val next = Attached(texture, size)
            attached = next
            PhonePreview.attach(next.target)
        }
        applyTransform()
    }

    /** Size of the image as shown: natural orientation, then the display rotation. */
    private fun shownSize(): Pair<Float, Float>? {
        val current = info ?: return null
        val size = current.size ?: return null
        val natural = if (current.sensorOrientation % 180 != 0) size.height to size.width else size.width to size.height
        return if (displayDegrees() % 180 != 0) natural.second.toFloat() to natural.first.toFloat()
        else natural.first.toFloat() to natural.second.toFloat()
    }

    private fun resize() {
        val (shownWidth, shownHeight) = shownSize() ?: return
        if (view.width == 0) return
        val maxHeight = (view.resources.displayMetrics.heightPixels * MAX_HEIGHT_FRACTION).toInt()
        val height = (view.width * shownHeight / shownWidth).toInt().coerceAtMost(maxHeight)
        if (view.layoutParams.height != height) view.layoutParams = view.layoutParams.apply { this.height = height }
    }

    private fun applyTransform() {
        val current = info ?: return
        val size = current.size ?: return
        val viewWidth = view.width.toFloat()
        val viewHeight = view.height.toFloat()
        if (viewWidth == 0f || viewHeight == 0f) return
        // Content in the device's natural orientation, which TextureView stretches over the whole view.
        val (contentWidth, contentHeight) =
            if (current.sensorOrientation % 180 != 0) size.height.toFloat() to size.width.toFloat()
            else size.width.toFloat() to size.height.toFloat()
        val rotation = (360 - displayDegrees()) % 360
        val (shownWidth, shownHeight) = if (rotation % 180 != 0) contentHeight to contentWidth else contentWidth to contentHeight
        val scale = min(viewWidth / shownWidth, viewHeight / shownHeight)
        val matrix = Matrix().apply {
            setScale(contentWidth * scale / viewWidth, contentHeight * scale / viewHeight, viewWidth / 2, viewHeight / 2)
            postRotate(rotation.toFloat(), viewWidth / 2, viewHeight / 2)
        }
        view.setTransform(matrix)
    }

    private fun displayDegrees(): Int = when (view.display?.rotation) {
        Surface.ROTATION_90 -> 90
        Surface.ROTATION_180 -> 180
        Surface.ROTATION_270 -> 270
        else -> 0
    }

    private companion object {
        const val MAX_HEIGHT_FRACTION = 0.55f
    }
}
