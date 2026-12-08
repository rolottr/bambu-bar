import QtQuick
import QtQuick.Controls as Controls

Canvas {
    id: reel
    required property var spool
    required property bool active
    required property color ink
    required property color accent
    required property color surface
    implicitWidth: 40; implicitHeight: 40
    onSpoolChanged: requestPaint()
    onActiveChanged: requestPaint()
    onInkChanged: requestPaint()
    onAccentChanged: requestPaint()
    onSurfaceChanged: requestPaint()
    onPaint: {
        const c = getContext("2d")
        c.reset()
        const center = width / 2
        const start = -Math.PI / 2
        function circle(r) { c.beginPath(); c.arc(center, center, r, 0, 2*Math.PI) }
        const pad = Math.max(3.5, width * 0.125)
        const disc = Math.max(4, center - pad)
        const hub = Math.max(2.5, width * 0.1)
        circle(center - 1.5)
        c.lineWidth = Math.max(1.8, width * 0.0625); c.strokeStyle = Qt.alpha(ink,.15); c.stroke()
        if (spool.empty) {
            circle(Math.max(3, disc - 1))
            c.setLineDash([2,3]); c.lineWidth = 1; c.strokeStyle = Qt.alpha(ink,.34); c.stroke()
            return
        }
        const amount = spool.fraction ?? (active ? 1 : 0)
        if (amount > 0) {
            c.beginPath(); c.arc(center, center, center - 1.5, start, start + 2*Math.PI*Math.min(1,amount))
            c.lineCap = "round"; c.strokeStyle = active ? accent : Qt.alpha(ink,.7); c.stroke()
        }
        const colors = spool.colors?.length ? spool.colors : [spool.color || ink]
        const fill = c.createLinearGradient(pad,pad,width-pad,height-pad)
        colors.forEach((color,i) => fill.addColorStop(i/Math.max(1,colors.length-1),color))
        circle(disc); c.fillStyle = fill; c.fill()
        const gloss = c.createLinearGradient(pad,pad,width-pad,height-pad)
        gloss.addColorStop(0,"#50ffffff"); gloss.addColorStop(.5,"transparent"); gloss.addColorStop(1,"#50000000")
        c.fillStyle = gloss; c.fill()
        for (const r of [disc - width * 0.05, disc - width * 0.125]) {
            if (r > hub + 0.5) { circle(r); c.lineWidth = .8; c.strokeStyle = Qt.rgba(0,0,0,.22); c.stroke() }
        }
        circle(hub); c.fillStyle = surface; c.fill(); c.strokeStyle = Qt.rgba(1,1,1,.45); c.stroke()
    }
    HoverHandler { id: hover }
    Controls.ToolTip.visible: hover.hovered && !!spool.tooltip
    Controls.ToolTip.text: spool.tooltip || ""
}
