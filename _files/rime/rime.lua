-- mason-cloud-loader-begin
-- Cloud queries are debounced by a background worker and disabled by default.
local ok, err = pcall(function()
  local cloud = require("mason_cloud")
  cloud_pinyin_processor = cloud.processor
  cloud_pinyin_translator = cloud.translator
end)
if not ok then
  cloud_pinyin_processor = function() return 2 end
  cloud_pinyin_translator = function() end
  log.error("云候选加载失败，已跳过: " .. tostring(err))
end
-- mason-cloud-loader-end
