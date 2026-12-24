package com.macapk.loader;

import android.view.View;
import com.macapk.loader.view.ViewHost;
import java.util.*;
import java.util.concurrent.atomic.AtomicLong;

// One private store process, main looper only. Windows invokes the published
// UIA element. Every callback must re-read the live provider before acting.
final class StoreUi {
  private static final boolean updating = System.getenv("SR_STORE_UPDATE_CODE") != null;
  static boolean validMode(String install, String code) {
    if (code == null) return "1".equals(install);
    return install == null && code.matches("[1-9][0-9]{0,9}") && Long.parseLong(code) <= Integer.MAX_VALUE;
  }
  static final boolean enabled = "1".equals(System.getenv("SR_STORE_UIA"))
      && "1".equals(System.getenv("WINAPK_SR_STORE"))
      && validMode(System.getenv("SR_DESKTOP_INSTALL"), System.getenv("SR_STORE_UPDATE_CODE"));
  static final AtomicLong navigation = new AtomicLong();
  private static final int WAIT = 0, MENU = 2, OPENED = 3, SHARE = 4, PENDING = 5, DOWNLOAD = 6,
                           SENDING = 7, SENT = 8, PROGRESS = 9, OPT_OUT = 10, VERIFY = 11, CONTINUE = 12;
  private static boolean welcomed;
  private static String welcomeTree;

  // Compose exposes the state on a child and Invoke on its enclosing row.
  // Require two distinct sibling actions and the exact label in that same row.
  static long welcomeAction(String snap, int step) {
    var nodes = new HashMap<String, String[]>();
    String[] label = null, state = null, next = null;
    int actions = 0;
    for (String row : snap.split("\036")) {
      if (!row.startsWith("N")) continue;
      String[] n = row.split("\037", -1);
      if (n.length < 11 || nodes.put(n[1], n) != null) return 0;
      int flags = Integer.parseInt(n[3]);
      if ((flags & 32) != 0) {
        if (state != null || !"android.widget.CheckBox".equals(n[5])) return 0;
        state = n;
      }
      if ("Соглашаюсь на получение рекламных материалов".equals(n[8])) {
        if (label != null) return 0;
        label = n;
      }
      if ("Продолжить".equals(n[8])) {
        if (next != null) return 0;
        next = n;
      }
      if (Arrays.asList(n[n.length - 2].split(",")).contains("16")) actions++;
    }
    if (actions != 2 || label == null || state == null || next == null) return 0;
    var textParent = nodes.get(label[2]);
    var checkParent = nodes.get(state[2]);
    if (textParent == null || checkParent == null || !textParent[2].equals(checkParent[2])) return 0;
    var row = nodes.get(textParent[2]);
    var button = nodes.get(next[2]);
    if (row == null || button == null || row == button || !row[2].equals(button[2])
        || !nodes.containsKey(row[2])) return 0;
    for (var n : List.of(label, state, next, textParent, checkParent, row, button))
      if ((Integer.parseInt(n[3]) & 513) != 513) return 0;
    for (var n : List.of(row, button))
      if ((Integer.parseInt(n[3]) & 8) == 0 ||
          !Arrays.asList(n[n.length - 2].split(",")).contains("16")) return 0;
    boolean checked = (Integer.parseInt(state[3]) & 64) != 0;
    if (step != (checked ? OPT_OUT : CONTINUE)) return 0;
    long id = Long.parseLong((checked ? row : button)[1]);
    return clear(snap, id) ? id : 0;
  }

  private static int phase, providers, equal;
  private static long generation, button, target;
  private static View candidate, savedView;
  private static Object provider;
  private static String savedGroup, previous;
  private static StoreShare proof;
  private static final QueueStop stop = new QueueStop();

  // Codes are decoded by StoreAutomation.Detail. No provider text leaves the JVM.
  static void fail(int reason) {
    if (phase < 0)
      return;
    if (proof != null)
      proof.cancel();
    HostAccessibility.storeStep(phase, -1, reason);
    phase = -1;
  }

  private static boolean active() {
    return phase >= 0 && HostAccessibility.active() && generation == navigation.get()
        && HostAccessibility.storeStep(phase, phase, 0);
  }

  private static void move(int next, long node) {
    if (!active() || !HostAccessibility.storeStep(phase, next, node))
      throw new IllegalStateException();
    phase = next;
    reads = 0;
    target = node;
    previous = null;
    equal = 0;
  }

  // First load can briefly add a second root while the button group stays
  // identical. Keep the desktop stability window (four samples 250 ms apart)
  // on the complete provider tree before opening the menu.
  private static long stableSince;
  private static boolean stable(String value) {
    long now = android.os.SystemClock.uptimeMillis();
    if (!value.equals(previous)) stableSince = now;
    equal = value.equals(previous) ? equal + 1 : 1;
    previous = value;
    return phase == WAIT ? equal >= 4 && now - stableSince >= 750 : equal >= 3;
  }

  private static int location() {
    candidate = null;
    providers = 0;
    var roots = ViewHost.get().accessibilityRoots();
    for (View root : roots) visit(root);
    if (providers != 1) return providers == 0 ? 32 : 33;
    if (!safeWindow()) return 34;
    return clearLayer(candidate) ? 0 : 35;
  }

  private static String tree() throws Exception {
    if (location() != 0 || candidate != savedView || provider != candidate.getAccessibilityNodeProvider()
        || !active())
      throw new IllegalStateException();
    String snapshot = readTree(candidate);
    stop.scan(snapshot);
    if (stop.stopped())
      throw new IllegalStateException();
    return snapshot;
  }

  private static long find(String snapshot, int step) {
    long found = 0;
    for (String row : snapshot.split("\036")) {
      if (!row.startsWith("N"))
        continue;
      var cells = row.split("\037", -1);
      if (!Arrays.asList(cells[cells.length - 2].split(",")).contains("16"))
        continue;
      long id = Long.parseLong(cells[1]);
      if (step == MENU        ? menuNode(snapshot, id) == null
              : step == SHARE ? !shareTarget(snapshot, id)
                              : group(snapshot, id) == null)
        continue;
      if (found != 0 || id == 0)
        throw new IllegalStateException();
      found = id;
    }
    return found;
  }

  private static boolean original(String snapshot) {
    return savedGroup.equals(group(snapshot, button)) && find(snapshot, DOWNLOAD) == button
        && clear(snapshot, button);
  }

  private static final java.util.regex.Pattern percentLabel = java.util.regex.Pattern.compile(
      "(?iu)(?:загружается\\s*[:,]?\\s*)?([0-9]{1,3})(?:[.,][0-9]+)?[\\s\\u00a0]*%");
  static int percent(CharSequence text) {
    if (text == null || text.length() > 64) return -1;
    var match = percentLabel.matcher(text.toString().strip());
    if (!match.matches()) return -1;
    int value = Integer.parseInt(match.group(1));
    return value <= 100 ? value : -1;
  }
  static int percent(float min, float max, float current) {
    if (!Float.isFinite(min) || !Float.isFinite(max) || !(min < max && current >= min && current <= max))
      return -1;
    return (int)(100 * ((double)current - min) / ((double)max - min));
  }
  static int combine(int a, int b) {
    if (a == -1) return b;
    if (b == -1 || a == b) return a;
    return -2; // Conflicting indicators must not extend the wait.
  }

  // A second root is normal during download. Observe only, never invoke it.
  private static void observe() {
    candidate = null;
    providers = 0;
    for (View root : ViewHost.get().accessibilityRoots()) visit(root);
    if (providers != 1 || candidate != savedView
        || provider != candidate.getAccessibilityNodeProvider())
      return;
    var queue = new ArrayDeque<Integer>();
    queue.add(-1);
    var seen = new HashSet<Integer>();
    boolean progress = false;
    int value = -1;
    while (!queue.isEmpty() && seen.size() < 300) {
      int id = queue.remove();
      if (!seen.add(id))
        continue;
      var node = candidate.getAccessibilityNodeProvider().createAccessibilityNodeInfo(id);
      if (node == null)
        continue;
      var bounds = new android.graphics.Rect();
      node.getBoundsInScreen(bounds);
      if (bounds.top >= 90 && bounds.bottom <= 285) {
        String text =
            (node.getText() + " " + node.getContentDescription()).toUpperCase(Locale.ROOT);
        stop.observe(text);
        progress |= text.contains("ЗАГРУЖАЕТСЯ") || text.contains("%")
            || text.contains("ПРИОСТАНОВИТЬ") || node.getRangeInfo() != null;
        if (bounds.top >= 150 && bounds.bottom <= 260 && !bounds.isEmpty()) {
          var range = node.getRangeInfo();
          int reading = range == null ? -1 : percent(range.getMin(), range.getMax(), range.getCurrent());
          if (reading < 0) reading = combine(percent(node.getText()), percent(node.getContentDescription()));
          value = combine(value, reading);
        }
        if (text.contains("УСТАНОВИТЬ"))
          throw new IllegalStateException();
      }
      for (int i = 0; i < node.getChildCount(); i++)
        queue.add(android.view.accessibility.AccessibilityNodeInfo.getVirtualDescendantId(
            node.getChildId(i)));
    }
    if (stop.stopped())
      throw new IllegalStateException();
    if (progress && phase == SENT)
      move(PROGRESS, 0);
    if (phase == PROGRESS && value > 0 && queue.isEmpty())
      HostAccessibility.storeStep(PROGRESS, PROGRESS, 1000 + value);
  }

  private static boolean refreshPending;
  private static int reads;

  // A menu animation may finish without another accessibility event. Re-read
  // the provider on the main looper, never repeat the action.
  private static void refresh() {
    // A progressing transfer can last up to the desktop's eight-minute limit.
    if (refreshPending || phase < 0 || reads >= (phase == WAIT ? 90 : phase == PROGRESS ? 960 : phase == SENT ? 240 : 16))
      return;
    int expected = phase;
    refreshPending = true;
    new android.os.Handler(android.os.Looper.getMainLooper()).postDelayed(() -> {
      refreshPending = false;
      if (phase == expected) reads++;
      if (phase >= 0 && HostAccessibility.active()) HostAccessibility.hostRefresh();
    }, (phase == SENT || phase == PROGRESS) ? 500 : phase == WAIT && previous == null ? 450 : 125);
  }

  static String snapshot() {
    if (phase < 0)
      return null;
    int reason = 1;
    try {
      refresh();
      if (phase == SENT || phase == PROGRESS) {
        observe();
        return null;
      }
      if (phase == WAIT) {
        if (!HostAccessibility.storeStep(WAIT, WAIT, 0)) {
          previous = null;
          return null;
        }
        int blocked = location();
        if (blocked != 0) {
          HostAccessibility.storeStep(WAIT, WAIT, blocked);
          previous = null;
          return null;
        }
        reason = 2;
        String snap = readTree(candidate);
        stop.scan(snap);
        if (stop.stopped()) {
          reason = "paused".equals(stop.state("")) ? 3 : 4;
          throw new IllegalStateException();
        }
        if (!welcomed && snap.contains("Соглашаюсь на получение рекламных материалов")) {
          reason = 5;
          int step = welcomeAction(snap, OPT_OUT) != 0 ? OPT_OUT : CONTINUE;
          long action = welcomeAction(snap, step);
          if (action == 0) throw new IllegalStateException();
          HostAccessibility.storeStep(WAIT, WAIT, 36);
          if (stable(snap)) {
            savedView = candidate;
            provider = candidate.getAccessibilityNodeProvider();
            generation = navigation.get();
            welcomeTree = snap;
            move(step, action);
          }
          return snap;
        }
        reason = 6;
        long id = find(snap, DOWNLOAD);
        if (id == 0) {
          HostAccessibility.storeStep(WAIT, WAIT, 37);
          previous = null;
          return snap;
        }
        long menu = find(snap, MENU);
        String card = group(snap, id);
        if (menu == 0 || !clear(snap, id)) {
          HostAccessibility.storeStep(WAIT, WAIT, menu == 0 ? 38 : 39);
          previous = null;
          return snap;
        }
        HostAccessibility.storeStep(WAIT, WAIT, 40);
        if (!stable(snap))
          return snap;
        button = id;
        savedView = candidate;
        provider = candidate.getAccessibilityNodeProvider();
        savedGroup = card;
        generation = navigation.get();
        move(MENU, menu);
        return snap;
      }
      reason = 7;
      String snap = tree();
      reason = 8;
      if (phase == VERIFY) {
        long next = welcomeAction(snap, CONTINUE);
        if (next != 0 && stable(snap)) {
          welcomeTree = snap;
          move(CONTINUE, next);
        } else if (next == 0 && !snap.equals(welcomeTree)) {
          throw new IllegalStateException();
        }
      } else if (phase == OPT_OUT || phase == CONTINUE) {
        if (!snap.equals(welcomeTree) || welcomeAction(snap, phase) != target)
          throw new IllegalStateException();
      } else if (phase == OPENED) {
        long share = find(snap, SHARE);
        if (share != 0 && stable(snap))
          move(SHARE, share);
      } else if (phase == PENDING && proof != null) {
        boolean card = original(snap);
        int detail = pendingDetail(proof.status(), card);
        if (pendingEnded(detail)) {
          fail(detail);
          return null;
        }
        HostAccessibility.storeStep(PENDING, PENDING, detail);
        if (proof.matched() && card && stable(savedGroup))
          move(DOWNLOAD, button);
      } else if (phase == MENU || phase == DOWNLOAD) {
        if (!original(snap) || (phase == MENU && find(snap, MENU) != target))
          throw new IllegalStateException();
      } else if (phase == SHARE && !shareTarget(snap, target))
        throw new IllegalStateException();
      return snap;
    } catch (Exception | LinkageError failure) {
      fail(reason);
      return null;
    }
  }

  static int pendingDetail(int status, boolean card) {
    return 16 | status | (card ? 8 : 0);
  }

  // A closed or expired proof cannot be revived by a later reply or redraw.
  // This check can only refuse. Download still requires a fresh consume().
  static boolean pendingEnded(int detail) {
    return (detail & 4) != 0 || (detail & 3) == 2;
  }

  private static boolean sendShare(long id) {
    try {
      if (!shareTarget(tree(), id))
        return false;
      move(PENDING, id);
      return ViewHost.get().accessibilityPerform(id, 16, null, 0, 0, 0);
    } catch (Exception failure) {
      return false;
    }
  }

  static void perform(long id, int action) {
    // UIA may request focus before Invoke. Do not move focus or spend the click permit.
    if (action == android.view.accessibility.AccessibilityNodeInfo.ACTION_FOCUS)
      return;
    try {
      if (action != 16 || id != target || id == 0)
        throw new IllegalStateException();
      String snap = tree();
      if (phase == SHARE && shareTarget(snap, id)) {
        proof = StoreShare.begin(
            provider, savedGroup, generation, StoreUi::active, () -> sendShare(id));
        if (proof == null)
          fail(9);
        return;
      }
      if ((phase == OPT_OUT || phase == CONTINUE) && snap.equals(welcomeTree)
          && welcomeAction(snap, phase) == id) {
        welcomed = phase == CONTINUE;
        move(welcomed ? WAIT : VERIFY, id);
      } else if (phase == MENU && find(snap, MENU) == id && original(snap)) {
        move(OPENED, id);
      } else if (phase == DOWNLOAD && button == id && original(snap) && proof != null
          && proof.consume(provider, group(snap, id), navigation.get())) {
        move(SENDING, id);
      } else
        throw new IllegalStateException();
      if (!ViewHost.get().accessibilityPerform(id, 16, null, 0, 0, 0))
        throw new IllegalStateException();
      if (phase == SENDING)
        move(SENT, 0);
    } catch (Exception | LinkageError failure) {
      fail(10);
    }
  }
  static boolean safeWindow() {
    var roots = com.macapk.loader.view.ViewHost.get().accessibilityRoots();
    var a = ActivityHost.peek();
    if (roots.size() != 1 || a == null || candidate == null || !candidate.isAttachedToWindow()
        || !candidate.isShown() || !roots.get(0).hasWindowFocus()
        || a.getWindow().getDecorView() != roots.get(0) || candidate.getRootView() != roots.get(0)
        || !"ru.vk.store".equals(a.getPackageName())
        || !"ru.vk.store".equals(candidate.getContext().getPackageName())
        || !"https://www.rustore.ru/catalog/app/ru.yandex.smartreserve".equals(
            a.getIntent().getDataString()))
      return false;
    for (android.view.View v = candidate; v.getParent() instanceof android.view.ViewGroup g; v = g)
      for (int i = 0; i < g.getChildCount(); i++)
        if (g.getChildAt(i) != v && g.getChildAt(i).isShown())
          return false;
    return true;
  }
  static String group(String snapshot, long id) {
    return group(snapshot, id, updating);
  }
  static String group(String snapshot, long id, boolean update) {
    var rows = new java.util.HashMap<String, String[]>();
    for (String r : snapshot.split("\036"))
      if (r.startsWith("N")) {
        var c = r.split("\037", -1);
        if (rows.put(c[1], c) != null)
          return null;
      }
    var target = rows.get("" + id);
    if (target == null
        || !java.util.Arrays.asList(target[target.length - 2].split(",")).contains("16"))
      return null;
    var b = target[4].split(",");
    if (Integer.parseInt(b[0]) > 180 || Integer.parseInt(b[2]) < 180 || Integer.parseInt(b[1]) > 204
        || Integer.parseInt(b[3]) < 204)
      return null;
    int title = 0, pub = 0, label = 0;
    var out = new java.util.ArrayList<String>();
    for (var c : rows.values()) {
      var v = c;
      boolean within = false, button = false;
      for (int i = 0; v != null && i < 40; i++) {
        if (v == target)
          button = true;
        if (v[1].equals(target[2])) {
          within = true;
          break;
        }
        v = rows.get(v[2]);
      }
      if (!within)
        continue;
      String text =
          c[8].strip().toUpperCase(java.util.Locale.ROOT).replaceAll("[\\s\\u00a0]+", " ");
      if (text.equals("СМАРТРЕЗЕРВ") || text.equals("SMARTRESERVE"))
        title++;
      if (text.matches("ООО (?:«ЯНДЕКС»|\"ЯНДЕКС\"|ЯНДЕКС)"))
        pub++;
      if (button && !text.isEmpty()) {
        if (!text.equals("СКАЧАТЬ") && !(update && text.equals("ОБНОВИТЬ"))) return null;
        label++;
      }
      out.add(String.join("\037", c));
    }

    if (title != 1 || pub != 1 || label != 1)
      return null;
    java.util.Collections.sort(out);
    return String.join("\036", out);
  }
  static void visit(android.view.View v) {
    if (!v.isShown())
      return;
    if (v.getAccessibilityNodeProvider() != null) {
      candidate = v;
      providers++;
    }
    if (v instanceof android.view.ViewGroup g)
      for (int i = 0; i < g.getChildCount(); i++) visit(g.getChildAt(i));
  }
  static boolean clearLayer(android.view.View v) {
    for (;;) {
      if (v.getForeground() != null)
        return false;
      if (!(v.getParent() instanceof android.view.View next))
        return true;
      v = next;
    }
  }
  static String readTree(android.view.View v) throws Exception {
    return (String) Class.forName("com.winapk.aospviews.AccessibilityTree")
        .getMethod("snapshot", java.util.List.class)
        .invoke(null, java.util.List.of(v));
  }
  static String menuNode(String tree, long id) {
    String found = null;
    for (String r : tree.split("\036"))
      if (r.startsWith("N")) {
        String[] c = r.split("\037", -1);
        if (!java.util.Arrays.asList(c[c.length - 2].split(",")).contains("16"))
          continue;
        int[] b = box(c);
        if (b[0] > 327 || b[2] <= 328 || b[1] > 31 || b[3] <= 32)
          continue;
        if (found != null || !c[1].equals("" + id) || b[0] < 275 || b[1] < 0 || b[2] > 360
            || b[3] > 80)
          return null;
        found = r;
      }
    return found;
  }
  static boolean shareTarget(String tree, long id) {
    var rows = new java.util.HashMap<String, String[]>();
    String[] label = null;
    for (String row : tree.split("\036"))
      if (row.startsWith("N")) {
        var c = row.split("\037", -1);
        if (rows.put(c[1], c) != null)
          return false;
        if (c[8].strip().equalsIgnoreCase("Поделиться")
            || c[7].strip().equalsIgnoreCase("Поделиться")) {
          if (label != null)
            return false;
          label = c;
        }
      }
    for (int k = 0; k < 4 && label != null; k++, label = rows.get(label[2])) {
      if (java.util.Arrays.asList(label[label.length - 2].split(",")).contains("16")) {
        int[] b = box(label);
        return label[1].equals("" + id) && b[0] == 20 && b[2] == 340 && b[1] > 300
            && b[3] - b[1] == 60;
      }
    }
    return false;
  }
  static java.util.List<Long> path(java.util.Map<Long, Long> parents, long id) {
    var chain = new java.util.ArrayList<Long>();
    while (id != 0) {
      if (chain.size() > 64 || chain.contains(id))
        throw new IllegalArgumentException();
      chain.add(id);
      id = parents.get(id);
    }
    java.util.Collections.reverse(chain);
    return chain;
  }
  static boolean behind(String snap, long left, long right) {
    var parents = new java.util.HashMap<Long, Long>();
    for (String row : snap.split("\036"))
      if (row.startsWith("N")) {
        var c = row.split("\037", -1);
        if (parents.put(Long.parseLong(c[1]), Long.parseLong(c[2])) != null)
          throw new IllegalArgumentException();
      }
    var a = path(parents, left);
    var b = path(parents, right);
    int i = 0;
    while (i < Math.min(a.size(), b.size()) && a.get(i).equals(b.get(i))) i++;
    if (i == 0 || i >= Math.min(a.size(), b.size()))
      throw new IllegalArgumentException();
    if (b.size() - i != 1)
      return false;
    int first = -1;
    var provider = candidate.getAccessibilityNodeProvider();
    for (var edge : new long[] {a.get(i), b.get(i)}) {
      var n = provider.createAccessibilityNodeInfo(
          android.view.accessibility.AccessibilityNodeInfo.getVirtualDescendantId(edge));
      var rect = new android.graphics.Rect();
      n.getBoundsInScreen(rect);
      boolean parent = n.getParentNodeId() == a.get(i - 1);
      int ties = 0, total = 0;
      for (var e : parents.entrySet())
        if (e.getValue().equals(a.get(i - 1))) {
          var sibling = provider.createAccessibilityNodeInfo(
              android.view.accessibility.AccessibilityNodeInfo.getVirtualDescendantId(e.getKey()));
          if (sibling.getDrawingOrder() == n.getDrawingOrder())
            ties++;
          total++;
        }
      if (!parent || ties != 1 || n.getDrawingOrder() < 0)
        return false;
      if (edge == a.get(i))
        first = n.getDrawingOrder();
      else if (first <= n.getDrawingOrder() || n.isImportantForAccessibility()
          || n.isScreenReaderFocusable() || n.isFocusable() || n.isClickable()
          || n.isLongClickable() || n.isContextClickable() || n.isScrollable()
          || n.getTouchDelegateInfo() != null || n.getChildCount() != 0 || !n.isVisibleToUser()
          || n.getText() != null || n.getContentDescription() != null
          || n.getActionList().size() != 1 || n.getActionList().get(0).getId() != 64)
        return false;
    }
    return true;
  }
  static boolean clear(String snapshot, long id) {
    var nodes = new HashMap<String, String[]>();
    for (String row : snapshot.split("\036"))
      if (row.startsWith("N")) {
        String[] c = row.split("\037", -1);
        if (c.length < 10 || nodes.put(c[1], c) != null)
          return false;
      }
    var target = nodes.get(Long.toString(id));
    if (target == null)
      return false;
    var area = box(target);
    if (area[0] >= area[2] || area[1] >= area[3])
      return false;
    Set<String> parents = new HashSet<>();
    for (var n = target; n != null; n = nodes.get(n[2]))
      if (!parents.add(n[1]) || parents.size() > 64)
        return false;
    for (var n : nodes.values()) {
      if (parents.contains(n[1]))
        continue;
      var b = box(n);
      if (b[0] >= area[2] || b[1] >= area[3] || b[2] <= area[0] || b[3] <= area[1])
        continue;
      boolean child = false;
      var p = nodes.get(n[2]);
      for (int k = 0; k < 64 && p != null; k++, p = nodes.get(p[2]))
        if (p == target) {
          child = true;
          break;
        }

      boolean click = Arrays.asList(n[n.length - 2].split(",")).contains("16");
      if (click || (!child && !behind(snapshot, id, Long.parseLong(n[1])))) {
        return false;
      }
    }
    return true;
  }
  static int[] box(String[] n) {
    int[] b = Arrays.stream(n[4].split(",", -1)).mapToInt(Integer::parseInt).toArray();
    if (b.length != 4 || b[0] > b[2] || b[1] > b[3])
      throw new IllegalArgumentException();
    return b;
  }
}

final class QueueStop {
  private String reason;

  void observe(String text) {
    String value = text.toUpperCase(java.util.Locale.ROOT);
    if (value.contains("ОШИБКА") || value.contains("ПОВТОРИТЬ"))
      reason = "error";
    else if (reason == null && value.contains("ВОЗОБНОВИТЬ"))
      reason = "paused";
  }

  String state(String fallback) {
    return reason == null ? fallback : reason;
  }
  boolean stopped() {
    return reason != null;
  }

  void scan(String snapshot) {
    for (String row : snapshot.split("\036")) {
      if (!row.startsWith("N"))
        continue;
      String[] c = row.split("\037", -1);
      observe(c[7] + " " + c[8]);
    }
  }
}
