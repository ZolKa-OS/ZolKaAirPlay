/* ZolKaAirPlay : dialogue entre UxPlay et le lanceur.
 *
 * Inclus à la fin de renderers/video_renderer.c par build_usb.ps1 (accès au "renderer" courant).
 *   entrée standard : "rotate N"             N = 0..3 : 0, 90 (horaire), 180, 270 degrés
 *   sortie standard : "zolka video-size W H"  taille de l'image, à chaque changement (appareil tourné)
 * UxPlay n'annonce lui-même la taille qu'à la connexion.
 *
 * Distribué sous GPL-3.0, comme UxPlay.
 */
#include <stdio.h>
#include <string.h>

/* Exécuté dans la boucle principale : c'est elle qui crée et détruit les renderers. */
static gboolean zolka_apply_rotation(gpointer data) {
    if (!renderer || !renderer->pipeline || !GST_IS_BIN(renderer->pipeline)) return G_SOURCE_REMOVE;
    GstElement *sink = gst_bin_get_by_interface(GST_BIN(renderer->pipeline), GST_TYPE_VIDEO_OVERLAY);
    if (!sink) return G_SOURCE_REMOVE;
    if (g_object_class_find_property(G_OBJECT_GET_CLASS(sink), "rotate-method")) {
        g_object_set(sink, "rotate-method", GPOINTER_TO_INT(data), NULL);
    }
    gst_object_unref(sink);
    return G_SOURCE_REMOVE;
}

/* "deep-notify" couvre aussi autovideosink, qui ne crée sa vraie sortie qu'au démarrage. */
static void zolka_caps_changed(GstObject *pipeline, GstObject *pad, GParamSpec *spec, gpointer unused) {
    int w = 0, h = 0;
    (void) pipeline;
    (void) spec;
    (void) unused;
    if (!GST_IS_PAD(pad) || !GST_PAD_IS_SINK(GST_PAD(pad)) || !GST_IS_VIDEO_OVERLAY(GST_OBJECT_PARENT(pad))) return;
    GstCaps *caps = gst_pad_get_current_caps(GST_PAD(pad));
    if (!caps) return;
    GstStructure *s = gst_caps_get_structure(caps, 0);
    if (gst_structure_get_int(s, "width", &w) && gst_structure_get_int(s, "height", &h)) {
        printf("zolka video-size %d %d\n", w, h);
        fflush(stdout);
    }
    gst_caps_unref(caps);
}

/* Appelé à chaque nouveau pipeline, avant sa mise en lecture. */
static void zolka_watch_size(GstElement *pipeline) {
    g_signal_connect(pipeline, "deep-notify::caps", G_CALLBACK(zolka_caps_changed), NULL);
}

static gpointer zolka_control_thread(gpointer unused) {
    char line[64];
    int n;
    (void) unused;
    while (fgets(line, sizeof(line), stdin)) {
        if (sscanf(line, "rotate %d", &n) == 1 && n >= 0 && n <= 3) {
            g_idle_add(zolka_apply_rotation, GINT_TO_POINTER(n));
        }
    }
    return NULL;
}

static void zolka_control_start(void) {
    static gboolean started = FALSE;  /* video_renderer_init est rappelé à chaque reconnexion */
    if (started) return;
    started = TRUE;
    g_thread_unref(g_thread_new("zolka-control", zolka_control_thread, NULL));
}
