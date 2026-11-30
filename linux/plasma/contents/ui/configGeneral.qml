import QtQuick
import QtQuick.Layouts
import QtQuick.Controls as QQC2
import org.kde.kirigami as Kirigami
import org.kde.kcmutils as KCM
import "WidgetSelection.mjs" as WidgetSelection
KCM.SimpleKCM {
    id: root
    property alias cfg_size: size.currentIndex
    property string cfg_printer
    property int cfg_sizeDefault: 1
    property string cfg_printerDefault: ""
    property Connection connection: Connection {}
    Kirigami.FormLayout {
        QQC2.ComboBox {
            id: size
            Kirigami.FormData.label: i18n("Size:")
            model: [i18n("Small"), i18n("Medium"), i18n("Large")]
        }
        QQC2.ComboBox {
            Kirigami.FormData.label: i18n("Printer:")
            model: WidgetSelection.printerOptions(connection.snapshot, root.cfg_printer, i18n("Automatic"))
            textRole: "name"
            currentIndex: Math.max(0, model.findIndex(p => String(p.id || "").toLowerCase() === String(root.cfg_printer || "").toLowerCase()))
            onActivated: root.cfg_printer = model[currentIndex].id
        }
        QQC2.Label {
            text: i18n("Enable desktop widgets in Bambu Bar and keep the app running. Automatic follows the active printer.")
            wrapMode: Text.WordWrap
            Layout.maximumWidth: 360
        }
    }
}
