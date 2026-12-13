const { useState, useEffect, useMemo, useRef } = React;
const html = htm.bind(React.createElement);

const seedCategories = [
  { id: "recent", name: "最近打开", open: true, items: [
    { id: "r1", name: "项目资料", ext: ".lnk", kind: "folder" },
    { id: "r2", name: "设计稿", ext: ".psd", kind: "app", badge: "Ps", tone: "photoshop" },
    { id: "r3", name: "会议记录", ext: ".docx", kind: "file" },
    { id: "r4", name: "图片素材", ext: ".lnk", kind: "folder" },
    { id: "r5", name: "桌序 DeskZone", ext: ".lnk", kind: "app", badge: "Z", tone: "deskzone" },
    { id: "r6", name: "交互原型", ext: ".fig", kind: "app", badge: "F", tone: "figma" },
    { id: "r7", name: "临时文档", ext: ".txt", kind: "file" },
    { id: "r8", name: "常用工具", ext: ".lnk", kind: "folder" }
  ]},
  { id: "work", name: "工作资料", open: true, items: [
    { id: "w1", name: "项目资料", ext: ".lnk", kind: "folder" },
    { id: "w2", name: "产品需求", ext: ".docx", kind: "file" },
    { id: "w3", name: "视觉规范", ext: ".pdf", kind: "file" },
    { id: "w4", name: "会议记录", ext: ".lnk", kind: "folder" },
    { id: "w5", name: "图片素材", ext: ".lnk", kind: "folder" },
    { id: "w6", name: "发布计划", ext: ".xlsx", kind: "file" },
    { id: "w7", name: "交付文件", ext: ".lnk", kind: "folder" },
    { id: "w8", name: "参考资料", ext: ".pdf", kind: "file" }
  ]},
  { id: "tools", name: "专业工具", open: true, items: [
    { id: "t1", name: "Adobe Acrobat DC", ext: ".lnk", kind: "app", badge: "A", tone: "acrobat" },
    { id: "t2", name: "ArtCraft Launcher", ext: ".lnk", kind: "app", badge: "A", tone: "artcraft" },
    { id: "t3", name: "CorelDRAW 2025", ext: ".lnk", kind: "app", badge: "C", tone: "corel" },
    { id: "t4", name: "Adobe Photoshop 2025", ext: ".lnk", kind: "app", badge: "Ps", tone: "photoshop" },
    { id: "t5", name: "Adobe Illustrator 2025", ext: ".lnk", kind: "app", badge: "Ai", tone: "illustrator" },
    { id: "t6", name: "字体工具", ext: ".lnk", kind: "app", badge: "字", tone: "font" },
    { id: "t7", name: "图像转换", ext: ".lnk", kind: "app", badge: "图", tone: "image" },
    { id: "t8", name: "素材浏览器", ext: ".lnk", kind: "app", badge: "M", tone: "media" }
  ]},
  { id: "edit", name: "修图", open: false, items: [
    { id: "e1", name: "人像精修", ext: ".lnk", kind: "folder" },
    { id: "e2", name: "Lightroom", ext: ".lnk", kind: "app", badge: "Lr", tone: "photoshop" },
    { id: "e3", name: "导出成片", ext: ".lnk", kind: "folder" },
    { id: "e4", name: "滤镜预设", ext: ".zip", kind: "file" }
  ]},
  { id: "dev", name: "开发", open: false, items: [
    { id: "d1", name: "Visual Studio Code", ext: ".lnk", kind: "app", badge: "<>", tone: "code" },
    { id: "d2", name: "GitHub Desktop", ext: ".lnk", kind: "app", badge: "GH", tone: "github" },
    { id: "d3", name: "开发文档", ext: ".lnk", kind: "folder" },
    { id: "d4", name: "Docker Desktop", ext: ".lnk", kind: "app", badge: "D", tone: "docker" }
  ]},
  { id: "agent", name: "Agent工具", open: false, items: [
    { id: "a1", name: "WorkBuddy", ext: ".lnk", kind: "app", badge: "W", tone: "agent" },
    { id: "a2", name: "TRAE CN", ext: ".lnk", kind: "app", badge: "T", tone: "code" },
    { id: "a3", name: "OpenCode", ext: ".lnk", kind: "app", badge: "O", tone: "photoshop" },
    { id: "a4", name: "Qoder CN", ext: ".lnk", kind: "app", badge: "Q", tone: "qoder" }
  ]},
  { id: "daily", name: "日常应用", open: false, items: [
    { id: "g1", name: "浏览器", ext: ".lnk", kind: "app", badge: "◎", tone: "browser" },
    { id: "g2", name: "邮件", ext: ".lnk", kind: "app", badge: "✉", tone: "mail" },
    { id: "g3", name: "下载", ext: ".lnk", kind: "folder" },
    { id: "g4", name: "截图", ext: ".png", kind: "file" }
  ]},
  { id: "scripts", name: "脚本或文档", open: false, items: [
    { id: "s1", name: "整理脚本", ext: ".ps1", kind: "file" },
    { id: "s2", name: "使用说明", ext: ".md", kind: "file" },
    { id: "s3", name: "备份记录", ext: ".zip", kind: "file" }
  ]}
];

function BrandMark() {
  return html`<img class="brand-mark-image" src="/assets/DeskZoneLogoCompact.png" alt="" />`;
}

function FileGlyph({ item, showExtension }) {
  const label = item.name + (showExtension && item.ext ? item.ext : "");
  if (item.kind === "folder") {
    return html`<span class="file-glyph folder-glyph" aria-hidden="true"><i></i></span>`;
  }
  if (item.kind === "file") {
    const ext = (item.ext || "").replace(".", "").toUpperCase();
    return html`<span class="file-glyph document-glyph" aria-hidden="true"><b>${ext.slice(0, 3)}</b></span>`;
  }
  return html`<span class=${"file-glyph app-glyph tone-" + (item.tone || "default")} aria-label=${label}>${item.badge || "·"}</span>`;
}

function Toggle({ value, onChange, label }) {
  return html`<button class=${"switch " + (value ? "on" : "")} type="button" role="switch" aria-checked=${value} aria-label=${label} onClick=${() => onChange(!value)}><i></i></button>`;
}

function SettingRow({ label, value, onChange }) {
  return html`<div class="setting-row"><span class="setting-label">${label}</span><${Toggle} value=${value} label=${label} onChange=${onChange} /></div>`;
}

function SettingsPanel({ preferences, setPreference, onClose, onAction, updateStatus, onCheckUpdates }) {
  return html`<div class="settings-backdrop" onMouseDown=${e => e.target === e.currentTarget && onClose()}>
    <section class="settings-card" role="dialog" aria-modal="true" aria-label="设置" onMouseDown=${e => e.stopPropagation()}>
      <header class="settings-heading">
        <h2>设置</h2>
        <button class="icon-button dark-icon" type="button" aria-label="关闭设置" onClick=${onClose}>×</button>
      </header>
      <div class="settings-scroll">
        <h3>窗口</h3>
        <${SettingRow} label="锁定窗口位置与大小" value=${preferences.locked} onChange=${v => setPreference("locked", v)} />
        <${SettingRow} label="透明显示" value=${preferences.transparent} onChange=${v => setPreference("transparent", v)} />
        <${SettingRow} label="显示文件后缀" value=${preferences.showExtensions} onChange=${v => setPreference("showExtensions", v)} />

        <h3>启动与关闭</h3>
        <${SettingRow} label="开机自动启动" value=${preferences.autoStart} onChange=${v => setPreference("autoStart", v)} />
        <${SettingRow} label="启动时检查更新" value=${preferences.checkUpdatesOnStartup} onChange=${v => setPreference("checkUpdatesOnStartup", v)} />
        <${SettingRow} label="关闭时保留到通知区域" value=${preferences.closeToTray} onChange=${v => setPreference("closeToTray", v)} />

        <h3>数据</h3>
        <div class="data-actions">
          ${["打开文件夹", "导入", "导出", "备份"].map(label => html`<button key=${label} class="outline-button" type="button" onClick=${() => onAction(label)}>${label}</button>`)}
        </div>

        <h3>关于</h3>
        <div class="about-row">
          <span>桌序 DeskZone 1.1.0</span>
          <button class="outline-button" type="button" onClick=${onCheckUpdates}>检查更新</button>
        </div>
        ${updateStatus && html`<p class="update-status">${updateStatus}</p>`}
      </div>
      <button class="done-button" type="button" onClick=${onClose}>完成</button>
    </section>
  </div>`;
}

function SmartImportDialog({ onClose, onImport }) {
  return html`<div class="settings-backdrop import-backdrop" onMouseDown=${e => e.target === e.currentTarget && onClose()}>
    <section class="import-card" role="dialog" aria-modal="true" aria-label="智能导入" onMouseDown=${e => e.stopPropagation()}>
      <header class="settings-heading"><h2>智能导入</h2><button class="icon-button dark-icon" type="button" aria-label="关闭" onClick=${onClose}>×</button></header>
      <p class="import-copy">按名称匹配桌面项目与分类</p>
      <div class="import-match"><span class="match-icon folder-glyph"></span><span>设计素材</span><span class="match-arrow">→</span><span>工作资料</span><b>已匹配</b></div>
      <div class="import-match"><span class="match-icon document-glyph"></span><span>项目说明</span><span class="match-arrow">→</span><span>脚本或文档</span><b>已匹配</b></div>
      <div class="import-actions"><button class="outline-button" type="button" onClick=${onClose}>取消</button><button class="done-button import-primary" type="button" onClick=${onImport}>开始导入</button></div>
      <p class="prototype-note">网页原型只演示界面，不会读取或移动本机文件。</p>
    </section>
  </div>`;
}

function App() {
  const [categories, setCategories] = useState(seedCategories);
  const [mode, setMode] = useState("custom");
  const [query, setQuery] = useState("");
  const [preferences, setPreferences] = useState({
    locked: false,
    transparent: true,
    showExtensions: false,
    autoStart: true,
    checkUpdatesOnStartup: false,
    closeToTray: true
  });
  const [collapsed, setCollapsed] = useState(false);
  const [selectedItem, setSelectedItem] = useState(null);
  const [editingCategory, setEditingCategory] = useState(null);
  const [menuCategory, setMenuCategory] = useState(null);
  const [closedSmartGroups, setClosedSmartGroups] = useState({});
  const [dragging, setDragging] = useState(null);
  const [dragOver, setDragOver] = useState(null);
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [importOpen, setImportOpen] = useState(false);
  const [updateStatus, setUpdateStatus] = useState("");
  const [toast, setToast] = useState("");
  const [position, setPosition] = useState(() => ({ x: Math.max(12, window.innerWidth - 458), y: 16 }));
  const [size, setSize] = useState(() => ({ w: Math.min(438, window.innerWidth - 24), h: Math.min(900, window.innerHeight - 32) }));
  const moveRef = useRef(null);
  const resizeRef = useRef(null);

  useEffect(() => {
    document.documentElement.dataset.appearance = preferences.transparent ? "glass" : "solid";
  }, [preferences.transparent]);

  useEffect(() => {
    if (!toast) return undefined;
    const timer = window.setTimeout(() => setToast(""), 2100);
    return () => window.clearTimeout(timer);
  }, [toast]);

  useEffect(() => {
    const onMove = e => {
      if (moveRef.current && !preferences.locked) {
        const nextX = Math.min(Math.max(0, e.clientX - moveRef.current.dx), Math.max(0, window.innerWidth - size.w));
        const nextY = Math.min(Math.max(0, e.clientY - moveRef.current.dy), Math.max(0, window.innerHeight - 56));
        setPosition({ x: nextX, y: nextY });
      }
      if (resizeRef.current && !preferences.locked) {
        const width = Math.min(Math.max(370, e.clientX - resizeRef.current.x), Math.min(620, window.innerWidth - position.x));
        const height = Math.min(Math.max(500, e.clientY - resizeRef.current.y), window.innerHeight - position.y);
        setSize({ w: width, h: height });
      }
    };
    const onUp = () => { moveRef.current = null; resizeRef.current = null; };
    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onUp);
    return () => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onUp);
    };
  }, [preferences.locked, position.x, position.y, size.w]);

  const showToast = message => setToast(message);
  const setPreference = (key, value) => setPreferences(current => ({ ...current, [key]: value }));
  const toggleCategory = id => setCategories(current => current.map(category => category.id === id ? { ...category, open: !category.open } : category));
  const renameCategory = (id, value) => {
    const name = value.trim();
    if (name) setCategories(current => current.map(category => category.id === id ? { ...category, name } : category));
    setEditingCategory(null);
  };
  const addCategory = () => {
    const id = "category-" + Date.now();
    setCategories(current => [...current, { id, name: "新分类", open: true, items: [] }]);
    setEditingCategory(id);
    setMenuCategory(null);
  };

  const smartGroups = useMemo(() => {
    const allItems = categories.flatMap(category => category.items.map(item => ({ ...item, sourceCategory: category.id })));
    return [
      { id: "smart-apps", name: "应用和快捷方式", items: allItems.filter(item => item.kind === "app") },
      { id: "smart-folders", name: "文件夹", items: allItems.filter(item => item.kind === "folder") },
      { id: "smart-files", name: "文档和图片", items: allItems.filter(item => item.kind === "file") }
    ];
  }, [categories]);

  const sourceCategories = mode === "custom" ? categories : smartGroups;
  const visibleCategories = useMemo(() => sourceCategories.map(category => ({
    ...category,
    items: category.items.filter(item => {
      const itemName = item.name + (preferences.showExtensions && item.ext ? item.ext : "");
      const matches = !query || itemName.toLocaleLowerCase().includes(query.toLocaleLowerCase()) || category.name.toLocaleLowerCase().includes(query.toLocaleLowerCase());
      return matches;
    })
  })).filter(category => !query || category.name.toLocaleLowerCase().includes(query.toLocaleLowerCase()) || category.items.length > 0), [sourceCategories, query, preferences.showExtensions]);

  const moveItem = (fileId, fromId, toId) => {
    if (mode !== "custom" || fromId === toId) return;
    let moving = null;
    const next = categories.map(category => {
      if (category.id !== fromId) return category;
      moving = category.items.find(item => item.id === fileId);
      return { ...category, items: category.items.filter(item => item.id !== fileId) };
    });
    if (!moving) return;
    setCategories(next.map(category => category.id === toId ? { ...category, items: [...category.items, moving] } : category));
    showToast("已移动到 " + (categories.find(category => category.id === toId)?.name || "目标分类"));
  };

  const handleDrop = (event, categoryId) => {
    event.preventDefault();
    setDragOver(null);
    if (dragging && mode === "custom") moveItem(dragging.fileId, dragging.categoryId, categoryId);
    setDragging(null);
  };

  const runMenuAction = (category, action) => {
    setMenuCategory(null);
    if (action === "rename") setEditingCategory(category.id);
    if (action === "delete") {
      setCategories(current => current.filter(item => item.id !== category.id));
      showToast("分类已移除");
    }
  };

  const handleDataAction = label => {
    showToast(label + "：网页原型不会操作本机数据");
  };

  const panelStyle = {
    left: position.x + "px",
    top: position.y + "px",
    width: size.w + "px",
    height: collapsed ? "54px" : size.h + "px"
  };

  return html`<main class="desktop-scene" onClick=${() => { setSelectedItem(null); setMenuCategory(null); }}>
    <div class="wallpaper-glow" aria-hidden="true"></div>
    <div class="desktop-shortcuts" aria-hidden="true">
      <div class="desktop-shortcut"><span class="folder-glyph"></span><small>项目文件</small></div>
      <div class="desktop-shortcut"><span class="app-glyph tone-photoshop">Ps</span><small>图像编辑</small></div>
      <div class="desktop-shortcut"><span class="document-glyph"></span><small>临时文档</small></div>
      <div class="desktop-shortcut"><span class="app-glyph tone-code">VS</span><small>开发工具</small></div>
      <div class="desktop-shortcut"><span class="folder-glyph"></span><small>资料归档</small></div>
      <div class="desktop-shortcut"><span class="app-glyph tone-figma">F</span><small>设计工具</small></div>
    </div>

    <section class=${"panel " + (preferences.transparent ? "glass" : "solid") + (preferences.locked ? " locked" : "") + (collapsed ? " collapsed" : "")} style=${panelStyle} onClick=${e => e.stopPropagation()}>
      <header class="titlebar" onPointerDown=${e => { if (e.button !== 0 || preferences.locked || e.target.closest("button")) return; moveRef.current = { dx: e.clientX - position.x, dy: e.clientY - position.y }; }}>
        <div class="brand-lockup"><${BrandMark} /><strong>桌序</strong><span>DeskZone</span></div>
        <div class="title-spacer"></div>
        <button class="smart-import-button" type="button" onPointerDown=${e => e.stopPropagation()} onClick=${() => setImportOpen(true)}>智能导入</button>
        <button class="new-category-button" type="button" aria-label="新建分类" title="新建分类" onPointerDown=${e => e.stopPropagation()} onClick=${addCategory}>＋</button>
        <div class="title-separator"></div>
        <button class="icon-button" type="button" aria-label="切换透明显示" title="切换透明显示" onPointerDown=${e => e.stopPropagation()} onClick=${() => setPreference("transparent", !preferences.transparent)}>◐</button>
        <button class=${"icon-button " + (preferences.locked ? "is-active" : "")} type="button" aria-label="锁定位置" title="锁定位置" onPointerDown=${e => e.stopPropagation()} onClick=${() => setPreference("locked", !preferences.locked)}>${preferences.locked ? "▣" : "▢"}</button>
        <button class="icon-button" type="button" aria-label="设置" title="设置" onPointerDown=${e => e.stopPropagation()} onClick=${() => setSettingsOpen(true)}>⚙</button>
        <button class="icon-button collapse-button" type="button" aria-label="折叠" title="折叠" onPointerDown=${e => e.stopPropagation()} onClick=${() => setCollapsed(!collapsed)}>−</button>
        <button class="icon-button close-button" type="button" aria-label="关闭到通知区域" title="关闭到通知区域" onPointerDown=${e => e.stopPropagation()} onClick=${() => showToast("网页原型不会关闭桌面组件")}>×</button>
      </header>

      ${!collapsed && html`<div class="panel-content">
        <nav class="mode-tabs" aria-label="工作区模式">
          <button type="button" class=${mode === "custom" ? "active" : ""} onClick=${() => setMode("custom")}>自定义</button>
          <button type="button" class=${mode === "smart" ? "active" : ""} onClick=${() => setMode("smart")}>智能分组</button>
        </nav>

        <div class="search-box">
          <span class="search-icon" aria-hidden="true"></span>
          <input type="search" value=${query} placeholder="搜索文件、文件夹或快捷方式" aria-label="搜索文件、文件夹或快捷方式" onChange=${e => setQuery(e.target.value)} />
          ${query && html`<button type="button" aria-label="清空搜索" onClick=${() => setQuery("")}>×</button>`}
        </div>

        <div class="category-list">
          ${visibleCategories.map(category => {
            const isSmart = mode === "smart";
            const isOpen = isSmart ? !closedSmartGroups[category.id] : category.open;
            const count = category.items.length;
            return html`<section key=${category.id} class=${"category " + (dragOver === category.id ? "drop-active" : "")} onDragOver=${e => { if (mode === "custom") { e.preventDefault(); setDragOver(category.id); } }} onDragLeave=${() => setDragOver(null)} onDrop=${e => handleDrop(e, category.id)}>
              <header class="category-header" onClick=${() => isSmart ? setClosedSmartGroups(current => ({ ...current, [category.id]: !current[category.id] })) : toggleCategory(category.id)}>
                <button class="disclosure" type="button" aria-label=${isOpen ? "折叠分类" : "展开分类"} onClick=${e => { e.stopPropagation(); isSmart ? setClosedSmartGroups(current => ({ ...current, [category.id]: !current[category.id] })) : toggleCategory(category.id); }}>${isOpen ? "▾" : "▸"}</button>
                ${editingCategory === category.id && !isSmart ? html`<input class="category-name-input" autoFocus defaultValue=${category.name} onClick=${e => e.stopPropagation()} onBlur=${e => renameCategory(category.id, e.target.value)} onKeyDown=${e => { if (e.key === "Enter") e.currentTarget.blur(); if (e.key === "Escape") setEditingCategory(null); }} />` : html`<span class="category-name" onDoubleClick=${e => { e.stopPropagation(); if (!isSmart) setEditingCategory(category.id); }}>${category.name}</span>`}
                <span class="category-count">${count}</span>
                ${!isSmart && html`<div class="category-more-wrap" onClick=${e => e.stopPropagation()}>
                  <button class="more-button" type="button" aria-label=${category.name + "菜单"} onClick=${() => setMenuCategory(menuCategory === category.id ? null : category.id)}>•••</button>
                  ${menuCategory === category.id && html`<div class="category-menu">
                    <button type="button" onClick=${() => runMenuAction(category, "rename")}>重命名</button>
                    <button type="button" onClick=${() => runMenuAction(category, "delete")}>删除</button>
                  </div>`}
                </div>`}
              </header>
              ${isOpen && html`<div class="file-grid">
                ${category.items.map(item => html`<button key=${item.id} type="button" draggable=${mode === "custom" && !preferences.locked} class=${"file-item " + (selectedItem === item.id ? "selected" : "") + (dragging?.fileId === item.id ? " dragging" : "")} onClick=${e => { e.stopPropagation(); setSelectedItem(item.id); setMenuCategory(null); }} onDoubleClick=${() => showToast("网页原型不打开本机文件")} onDragStart=${e => { setDragging({ fileId: item.id, categoryId: category.id }); e.dataTransfer.effectAllowed = "move"; }} onDragEnd=${() => { setDragging(null); setDragOver(null); }}>
                  <${FileGlyph} item=${item} showExtension=${preferences.showExtensions} />
                  <span class="file-name">${item.name}${preferences.showExtensions ? item.ext : ""}</span>
                </button>`)}
                ${category.items.length === 0 && html`<div class="empty-category">暂无项目</div>`}
              </div>`}
            </section>`;
          })}
          ${visibleCategories.length === 0 && html`<div class="empty-search">没有找到匹配的项目</div>`}
        </div>
      </div>`}

      <div class="resize-hit-area" title="拖动以调整大小" onPointerDown=${e => { if (preferences.locked || e.button !== 0) return; e.stopPropagation(); resizeRef.current = { x: position.x, y: position.y }; }}></div>
      ${settingsOpen && html`<${SettingsPanel} preferences=${preferences} setPreference=${setPreference} onClose=${() => setSettingsOpen(false)} onAction=${handleDataAction} updateStatus=${updateStatus} onCheckUpdates=${() => { setUpdateStatus("已是最新版本"); showToast("检查完成"); }} />`}
      ${importOpen && html`<${SmartImportDialog} onClose=${() => setImportOpen(false)} onImport=${() => { setImportOpen(false); showToast("演示导入已完成，未操作本机文件"); }} />`}
      ${toast && html`<div class="toast" role="status">${toast}</div>`}
    </section>
  </main>`;
}

ReactDOM.createRoot(document.getElementById("root")).render(html`<${App} />`);
