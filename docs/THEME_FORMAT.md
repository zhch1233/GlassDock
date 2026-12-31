# GlassDock 美术风格主题格式规范 (`.gtheme.json` Schema v1)

GlassDock 使用标准化的 JSON 主题格式定义悬浮工具栏的美术风格，文件扩展名为 `.gtheme.json`。
用户可以在图形化设置界面的 **【外观与主题工坊】** 中直接可视化编辑、导入或导出主题，也可以手动编写 `.gtheme.json` 文件放入 `%APPDATA%\GlassDock\themes\` 目录自动加载。

## 完整字段规范

```json
{
  "schemaVersion": 1,
  "id": "my-custom-glass",
  "name": "我的自定义磨砂玻璃",
  "author": "YourName",
  "description": "简洁说明主题特点",
  "background": {
    "gradientStart": "#222630",
    "gradientEnd": "#161921",
    "gradientAngle": 90,
    "fillOpacity": 0.62
  },
  "border": {
    "color": "#FFFFFF",
    "thickness": 1.0,
    "opacity": 0.34,
    "innerHighlightColor": "#FFFFFF",
    "innerHighlightOpacity": 0.14,
    "cornerRadius": 18
  },
  "shadow": {
    "enabled": true,
    "color": "#000000",
    "blurRadius": 22,
    "depth": 4,
    "opacity": 0.42
  },
  "elements": {
    "textColor": "#F0F4FC",
    "hoverBackground": "#FFFFFF",
    "hoverOpacity": 0.18,
    "dividerColor": "#FFFFFF",
    "dividerOpacity": 0.25,
    "frequentBadgeColor": "#4DA3FF",
    "iconTileCornerRadius": 11,
    "capsulePaddingHorizontal": 10,
    "capsulePaddingVertical": 8,
    "itemSpacing": 4
  }
}
```

## 字段说明与合法范围

| 分组 | 字段 | 类型 | 范围 / 默认值 | 说明 |
|---|---|---|---|---|
| 顶层 | `schemaVersion` | int | `1` | 主题规范版本号 |
| 顶层 | `id` | string | 唯一标识 | 建议使用小写字母与连字符 |
| 顶层 | `name` | string | 显示名称 | 在主题列表中展示的中文/英文名称 |
| `background` | `gradientStart` / `gradientEnd` | hex color | `#RRGGBB` | 玻璃背景渐变起止颜色 |
| `background` | `gradientAngle` | number | `0 ~ 360` | 渐变角度（90 = 从上到下） |
| `background` | `fillOpacity` | number | `0.05 ~ 0.98` | 玻璃填充不透明度 |
| `border` | `color` | hex color | `#RRGGBB` | 扁平外边框颜色 |
| `border` | `thickness` | number | `0.0 ~ 4.0` | 外边框线宽（px） |
| `border` | `opacity` | number | `0.0 ~ 1.0` | 外边框不透明度 |
| `border` | `innerHighlightColor` / `innerHighlightOpacity` | hex / number | `0.0 ~ 0.8` | 内侧高光描边颜色与亮度 |
| `border` | `cornerRadius` | number | `0 ~ 36` | 胶囊圆角半径（px） |
| `shadow` | `enabled` / `color` / `blurRadius` / `depth` / `opacity` | bool / hex / number | 模糊 `0~48`，透明 `0~0.85` | 外阴影开关与参数 |
| `elements` | `textColor` | hex color | `#RRGGBB` | 标签、方案按钮与控制图标文字颜色 |
| `elements` | `hoverBackground` / `hoverOpacity` | hex / number | `0.04 ~ 0.65` | 鼠标悬停图标时的胶囊底色与透明度 |
| `elements` | `dividerColor` / `dividerOpacity` | hex / number | `0.05 ~ 0.85` | 区域分割线颜色与透明度 |
| `elements` | `frequentBadgeColor` | hex color | `#RRGGBB` | 自动常用推荐项目角标颜色 |
| `elements` | `iconTileCornerRadius` | number | `2 ~ 24` | 单个图标悬停圆角 |
| `elements` | `capsulePaddingHorizontal` / `capsulePaddingVertical` | number | `4 ~ 28` | 工具栏内边距（px） |
| `elements` | `itemSpacing` | number | `0 ~ 16` | 图标间距（px） |
