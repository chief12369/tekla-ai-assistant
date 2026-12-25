using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace TeklaAI.Services
{
    /// <summary>工具分类、Schema 清洗、中文名称映射。</summary>
    public static class ToolGate
    {
        // 会修改 Tekla 模型/图纸/文件系统的工具（需要确认或拦截）
        private static readonly Regex MutatingRx = new Regex(
            @"^tekla_(create|delete|modify|set_|save|update|issue|unissue|straighten|swap_handles|fix_column_handles|copy_|merge_|split_|place_|open_model|export_drawings_pdf)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static bool IsMutating(string name, JObject args)
        {
            if (string.IsNullOrEmpty(name)) return false;
            if (name == "tekla_run_csharp") return args != null && args.Value<bool?>("allowMutations") == true;
            return MutatingRx.IsMatch(name);
        }

        public static bool HasApplyParam(McpTool tool)
        {
            if (tool == null || tool.InputSchema == null) return false;
            var props = tool.InputSchema["properties"] as JObject;
            return props != null && props["apply"] != null;
        }

        /// <summary>把 MCP 的 JSON Schema 清洗成各主流大模型都能接受的函数参数 Schema。</summary>
        public static JObject SanitizeSchema(JObject schema)
        {
            JObject c;
            try { c = schema == null ? new JObject() : (JObject)schema.DeepClone(); }
            catch { c = new JObject(); }
            CleanSchema(c);
            if (c["type"] == null) c["type"] = "object";
            if (!(c["properties"] is JObject)) c["properties"] = new JObject();
            return c;
        }

        private static void CleanSchema(JObject o)
        {
            foreach (var k in new[] { "$schema", "$id", "$defs", "definitions", "$comment", "default", "title", "examples", "deprecated", "readOnly", "writeOnly", "contentMediaType" })
            {
                var p = o.Property(k);
                if (p != null) p.Remove();
            }
            var tp = o.Property("type");
            if (tp != null && tp.Value is JArray)
            {
                var arr = (JArray)tp.Value;
                var first = arr.FirstOrDefault(x => (string)x != "null" && x.Type == JTokenType.String);
                tp.Value = first != null ? new JValue((string)first) : new JValue("string");
            }
            var ep = o.Property("enum");
            if (ep != null && ep.Value is JArray)
            {
                var vals = ((JArray)ep.Value).Where(x => x.Type != JTokenType.Null).ToList();
                if (vals.Count > 0) ep.Value = new JArray(vals); else ep.Remove();
            }
            var rp = o.Property("required");
            if (rp != null && rp.Value is JArray && ((JArray)rp.Value).Count == 0) rp.Remove();

            if (o["properties"] is JObject props)
            {
                foreach (var p in props.Properties())
                {
                    if (p.Value is JObject ps) CleanSchema(ps);
                }
            }
            if (o["items"] is JObject items) CleanSchema(items);
            foreach (var comb in new[] { "anyOf", "allOf", "oneOf" })
            {
                if (o[comb] is JArray arr2)
                {
                    foreach (var it in arr2) { if (it is JObject so) CleanSchema(so); }
                }
            }
        }

        public static string Truncate(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "tekla_get_connection_info", "检查 Tekla 连接" },
            { "tekla_get_model_summary", "读取模型概况" },
            { "tekla_count_objects", "统计构件数量" },
            { "tekla_count_assemblies", "统计装配体数量" },
            { "tekla_list_objects", "查询构件列表" },
            { "tekla_find_objects", "查找构件" },
            { "tekla_get_properties", "读取构件属性" },
            { "tekla_get_object_by_guid", "读取对象" },
            { "tekla_get_object_udas", "读取自定义属性" },
            { "tekla_discover_udas", "发现自定义属性" },
            { "tekla_sum_weight", "重量统计" },
            { "tekla_group_weight_by", "分组重量统计" },
            { "tekla_analyze_by_material", "按材料分析" },
            { "tekla_list_distinct_values", "属性去重统计" },
            { "tekla_find_attributes_by_value", "按属性值筛选" },
            { "tekla_list_catalog", "查询目录库" },
            { "tekla_list_grids", "读取轴网" },
            { "tekla_list_control_lines", "读取控制线" },
            { "tekla_resolve_point", "解析坐标点" },
            { "tekla_list_assemblies", "列出装配体" },
            { "tekla_get_assembly_parts", "读取装配体零件" },
            { "tekla_get_selected_objects", "读取已选对象" },
            { "tekla_select_objects", "在 Tekla 中高亮对象" },
            { "tekla_get_numbering_status", "检查编号状态" },
            { "tekla_find_modeling_issues", "建模问题检查" },
            { "tekla_get_advanced_options", "读取高级选项" },
            { "tekla_get_part_solid", "读取零件实体" },
            { "tekla_get_solid_bbox", "读取实体包围盒" },
            { "tekla_get_part_curve_geometry", "读取曲线几何" },
            { "tekla_create_beam", "创建梁" },
            { "tekla_create_beams", "批量创建梁" },
            { "tekla_create_column", "创建柱" },
            { "tekla_create_column_grid", "按轴网创建柱" },
            { "tekla_create_beam_between_grids", "按轴网创建梁" },
            { "tekla_create_plate", "创建板" },
            { "tekla_generate_frame", "生成框架" },
            { "tekla_create_component", "创建组件/节点" },
            { "tekla_create_connection", "创建连接" },
            { "tekla_modify_part", "修改构件" },
            { "tekla_modify_parts", "批量修改构件" },
            { "tekla_modify_connections", "修改连接" },
            { "tekla_delete_objects", "删除对象" },
            { "tekla_set_object_udas", "设置自定义属性" },
            { "tekla_set_udas_by_filter", "按筛选批量设置属性" },
            { "tekla_swap_handles", "交换端部" },
            { "tekla_straighten_columns", "校直柱" },
            { "tekla_fix_column_handles", "修正柱端部" },
            { "tekla_copy_connection", "复制连接" },
            { "tekla_list_connections", "列出连接" },
            { "tekla_find_connections", "查找连接" },
            { "tekla_save_model", "保存模型" },
            { "tekla_open_model", "打开模型" },
            { "tekla_check_csharp", "编译校验 C# 脚本" },
            { "tekla_run_csharp", "运行 C# 脚本" },
            { "tekla_search_api", "检索 Tekla API" },
            { "tekla_get_api_doc", "查看 API 文档" },
            { "tekla_get_api_reference_status", "API 文档状态" },
            { "tekla_capture_view", "抓取视图截图" },
            { "tekla_render_schematic", "生成示意图" },
            { "tekla_list_drawings", "列出图纸" },
            { "tekla_get_drawing_summary", "图纸概况" },
            { "tekla_list_drawing_views", "列出图纸视图" },
            { "tekla_list_drawing_objects", "列出图纸对象" },
            { "tekla_export_drawings_pdf", "打印图纸为 PDF" },
            { "tekla_export_parts_file", "导出构件文件" },
            { "tekla_export_objects", "导出对象" },
        };

        public static string Label(string toolName)
        {
            if (string.IsNullOrEmpty(toolName)) return "工具";
            string v;
            if (Labels.TryGetValue(toolName, out v)) return v;
            return toolName.StartsWith("tekla_") ? toolName.Substring(6).Replace('_', ' ') : toolName;
        }
    }
}
