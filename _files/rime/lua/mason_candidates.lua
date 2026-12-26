-- Keep u prefixes visible and remove decorative learning/sentence comments.
local M = {}
local learning = require('mason_learning')
local json = require('json')
local hair_space = utf8.char(0x200A)
local cloud_badge = utf8.char(0x2601) .. utf8.char(0x2062)
local function emoji_text(text)
  for _, code in utf8.codes(text or '') do
    if (code >= 0x1F000 and code <= 0x1FFFF) or (code >= 0x2600 and code <= 0x27BF)
        or code == 0xFE0F then return true end
  end
  return false
end
function M.init(env)
  learning.prepare(env)
  env.radical_prefix = env.engine.schema.config:get_string('radical_lookup/prefix')
  env.emoji_enabled = learning.option(env, 'mason_input/emoji')
end
function M.func(input, env)
  local context = env.engine.context
  local segment = context.composition:back()
  local raw = context.input
  local emoji_enabled = env.emoji_enabled
  if emoji_enabled == nil then emoji_enabled = context:get_option('emoji') end
  local prefix = env.radical_prefix
  local preserve_prefix = (prefix == 'u' or prefix == 'UU') and segment
      and segment:has_tag('radical_lookup') and raw:sub(1, #prefix) == prefix
  local cloud_words = {}
  if env.engine.schema.config:get_bool('mason_cloud/enabled') == true then
    local serialized = context:get_property('mason_cloud_words') or ''
    if serialized ~= env.cloud_serialized then
      env.cloud_serialized, env.cloud_matches = serialized, {}
      if serialized ~= '' then
        local ok, words = pcall(json.decode, serialized)
        if ok and type(words) == 'table' then
          for _, word in ipairs(words) do
            if type(word) == 'string' then env.cloud_matches[word] = true end
          end
        end
      end
    end
    cloud_words = env.cloud_matches or {}
  end
  local count = 0
  local normal_count = 0
  local normal_prefix, deferred = {}, {}
  local prefix_flushed = false
  local cloud_seen = {}
  local explicit_symbols = raw:match('^uu[%w]+$') ~= nil
  local function emit_ordered(cand, lower_priority)
    count = count + 1
    if preserve_prefix then cand.preedit = raw end
    local comment = (cand.comment or ''):gsub(hair_space, ''):gsub('%s', '')
    if comment == '*' or comment == '∞' then cand.comment = '' end
    -- Keep the local candidate and its rank when cloud and local words agree.
    -- Uniquifier has already removed the duplicate cloud candidate here.
    if cloud_words[cand.text] and (cand.comment or '') == '' then cand.comment = cloud_badge end

    if lower_priority then
      if prefix_flushed then yield(cand) else deferred[#deferred + 1] = cand end
      return
    end
    normal_count = normal_count + 1
    if prefix_flushed then
      yield(cand)
    elseif normal_count <= 5 then
      normal_prefix[#normal_prefix + 1] = cand
    else
      for _, first in ipairs(normal_prefix) do yield(first) end
      for _, later in ipairs(deferred) do yield(later) end
      prefix_flushed = true
      yield(cand)
    end
  end
  learning.filter(input, env, function(cand)
    -- Explicit uu symbol codes still work. The switch controls automatic emoji,
    -- including emoji returned directly by a cloud provider or a user entry.
    if not emoji_enabled and not explicit_symbols and emoji_text(cand.text) then return end
    if cloud_words[cand.text] then
      if cloud_seen[cand.text] then return end
      cloud_seen[cand.text] = true
    end
    local lower_priority = cand.type == 'mason_cloud'
        or (not explicit_symbols and emoji_text(cand.text))
    emit_ordered(cand, lower_priority)
  end)
  if not prefix_flushed then
    for _, first in ipairs(normal_prefix) do yield(first) end
    for _, later in ipairs(deferred) do yield(later) end
  end
  -- An unmatched reverse lookup has no candidate and omits the affix from its
  -- preedit. Windows can commit that preedit when ending the composition.
  -- Keep a full literal candidate so both the editor and Enter retain the u.
  if preserve_prefix and count == 0 then
    local literal = Candidate('mason_literal', 0, #raw, raw, '')
    literal.preedit, literal.quality = raw, -1
    yield(literal)
  end
end
return M
