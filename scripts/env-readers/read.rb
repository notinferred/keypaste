# Reads each case's .env with Ruby's dotenv. Usage: read.rb <cases> <out>
require 'json'
require 'dotenv'

cases, out = ARGV
read = Dir.children(cases).to_h do |name|
  values = Dotenv.parse(File.join(cases, name, '.env'))
  [name, values.values_at('BEFORE', 'KEY', 'AFTER')]
rescue StandardError
  [name, ['error']]
end
File.write(out, JSON.generate({ 'ruby-dotenv' => read }))
