-- The settings writer builds this mapping from the selected Rime algebra.
local M = {}

function M.load(config)
  local source = config:get_string('mason_shuangpin/codes')
  if not source then return nil end
  local codes = {}
  for key, syllable in source:gmatch('([a-z][a-z;])=([a-z_]+)') do codes[key] = syllable end
  return codes
end

-- Pairs may be separated explicitly by apostrophes. Ambiguous and fuzzy-only
-- keys can be valid locally while lacking a single full-pinyin cloud query.
function M.parse(input, codes, decode)
  local index, syllables = 1, decode and {} or nil
  while index <= #input do
    local syllable = codes[input:sub(index, index + 1)]
    if not syllable or (decode and syllable == '_') then return nil end
    if decode then syllables[#syllables + 1] = syllable end
    index = index + 2
    if input:sub(index, index) == "'" then
      index = index + 1
      if index > #input then return nil end
    end
  end
  return decode and table.concat(syllables, "'") or true
end

function M.spell_semicolon(context, codes)
  if context:get_option('ascii_mode') then return false end
  local partial = context.input:sub(1, context.caret_pos):match('[a-z;]+$')
  if not partial or #partial % 2 ~= 1 or not codes[partial:sub(-1) .. ';'] then return false end
  local segment = context.composition:back()
  if not segment or not segment:has_tag('abc') then return false end
  context:push_input(';')
  return true
end

return M
