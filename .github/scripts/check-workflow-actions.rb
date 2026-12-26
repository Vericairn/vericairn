# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

require 'json'
require 'net/http'
require 'psych'
require 'set'
require 'uri'

# The shared checked-push policy validates workflow YAML, allowed references and pins. CI-08 separately verifies
# GitHub action identities and pins against the host. The documentation companion uses this script to capture
# the workflow references and allow list retained with a build.
module WorkflowActions
  DOCKER = /\Adocker:\/\/[A-Za-z0-9][A-Za-z0-9.\/:_-]*@sha256:[0-9a-fA-F]{64}\z/
  OWNER = /\A(?:actions\/|github\/|NuGet\/login@)/
  ENTRY = /\A(?<action>[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+(?:\/[A-Za-z0-9_.-]+)*@(?<commit>[0-9a-fA-F]{40}))[ \t]+owner=(?<owner_id>[1-9][0-9]{0,18})[ \t]+repository=(?<repository_id>[1-9][0-9]{0,18})\z/
  LOCAL_WORKFLOW = /\A\.\/\.github\/workflows\/([A-Za-z0-9_.-]*\.ya?ml)\z/
  LOCAL_ACTION = /\A\.\/\.github\/actions\/[A-Za-z0-9_.-]+(?:\/[A-Za-z0-9_.-]+)*\z/

  # GitHub entries carry their line, owner, repository, commit and ids. Digest-only container entries have no GitHub ids.
  def self.entries(list, errors)
    allowed = Set.new
    owners = {}
    repositories = {}
    entries = []
    source = File.binread(list).force_encoding(Encoding::UTF_8)
    unless source.valid_encoding?
      errors << 'actions.allow: expected UTF-8.'
      return [allowed, entries]
    end

    # Match the committed-tree reader: remove initial BOMs, recognize CRLF, CR and LF, and trim
    # the same Unicode whitespace as .NET at entry edges. Only spaces and tabs separate the IDs.
    edge_space = /[\u0009-\u000D\u0085\p{Z}]/
    source.sub(/\A\uFEFF+/, '').split(/\r\n|\r|\n/).each_with_index do |line, index|
      text = line.partition('#').first.gsub(/\A#{edge_space}+|#{edge_space}+\z/, '')
      next if text.empty?
      entry = ENTRY.match(text)
      action = DOCKER.match?(text) ? text : entry&.[](:action)
      if action.nil?
        errors << "actions.allow:#{index + 1}: record a full-SHA GitHub action with its ids or a container with a full SHA-256 digest."
        next
      end
      unless allowed.add?(action)
        errors << "actions.allow:#{index + 1}: duplicate pin: #{action}"
        next
      end
      next if entry.nil?

      if !OWNER.match?(action)
        errors << "actions.allow:#{index + 1}: action owner is not permitted: #{action}"
      else
        owner, repository = action.split('@', 2).first.split('/', 3)
        name = "#{owner}/#{repository}".downcase
        if owners.fetch(owner.downcase, entry[:owner_id]) != entry[:owner_id] || repositories.fetch(name, entry[:repository_id]) != entry[:repository_id]
          errors << "actions.allow:#{index + 1}: another entry records different ids for #{owner}/#{repository}"
        end
        owners[owner.downcase] = entry[:owner_id]
        repositories[name] = entry[:repository_id]
        entries << { line: index + 1, owner: owner, repository: repository, commit: entry[:commit],
                     owner_id: Integer(entry[:owner_id], 10), repository_id: Integer(entry[:repository_id], 10) }
      end
    end
    [allowed, entries]
  end

  def self.check(directory, &observe)
    errors = []
    list = File.join(directory, 'actions.allow')
    return [Set.new, ['Missing actions.allow beside the workflows.']] unless File.file?(list)

    allowed, = entries(list, errors)
    files = Dir.glob(File.join(directory, '*.{yml,yaml}')).sort
    errors << 'No workflows found.' if files.empty?
    files.each do |path|
      file = File.basename(path)
      begin
        Psych.parse_stream(File.read(path)).children.each do |document|
          visit(document, file, allowed, errors, directory, &observe)
        end
      rescue Psych::Exception => e
        errors << "#{file}: invalid YAML: #{e.message}"
      end
    end
    [allowed, errors]
  end

  def self.resolve(node, anchors)
    node.is_a?(Psych::Nodes::Alias) ? anchors[node.anchor] : node
  end

  def self.fields(node, anchors)
    mapping = resolve(node, anchors)
    return {} unless mapping.is_a?(Psych::Nodes::Mapping)

    mapping.children.each_slice(2).each_with_object({}) do |(key, value), fields|
      name = resolve(key, anchors)
      fields[name.value] = [key, resolve(value, anchors)] if name.is_a?(Psych::Nodes::Scalar)
    end
  end

  def self.visit(document, file, allowed, errors, directory, &observe)
    anchors = document.each_with_object({}) do |node, table|
      table[node.anchor] = node if node.respond_to?(:anchor) && node.anchor && !node.is_a?(Psych::Nodes::Alias)
    end
    uses = []
    step_lists = Set.new
    _, jobs = fields(document.root, anchors)['jobs']
    fields(jobs, anchors).values.map(&:last).uniq.each do |job|
      definition = fields(job, anchors)
      uses << definition['uses']
      _, steps = definition['steps']
      step_lists.add(steps) if steps.is_a?(Psych::Nodes::Sequence)
    end
    step_lists.each do |steps|
      steps.children.each { |step| uses << fields(step, anchors)['uses'] }
    end

    uses.compact.uniq.each do |key, value|
      action = value.is_a?(Psych::Nodes::Scalar) ? value.value : nil
      line = key.start_line + 1
      observe&.call(file, line, action, value) if action
      workflow = action && LOCAL_WORKFLOW.match(action)
      # The committed-tree policy checks local action manifests. The companion captures the workflow's reference.
      local_action = action && LOCAL_ACTION.match?(action) && action.split('/').drop(1).none? { |part| part == '.' || part == '..' }
      if workflow && !File.file?(File.join(directory, workflow[1]))
        errors << "#{file}:#{line}: no workflow #{workflow[1]} beside this one."
      elsif !workflow && !local_action && !allowed.include?(action)
        errors << "#{file}:#{line}: uses must name an allowed pin or a local workflow or action."
      end
    end
  end

  # CI-08: each entry's recorded ids against the repository GitHub serves under its name, and its pinned commit in that
  # repository. fetch takes an API path and returns the parsed body, or nil when GitHub does not serve it as is.
  def self.check_identities(directory, fetch)
    errors = []
    list = File.join(directory, 'actions.allow')
    return ['Missing actions.allow beside the workflows.'] unless File.file?(list)

    _, found = entries(list, errors)
    return errors unless errors.empty?

    found.each do |entry|
      where = "actions.allow:#{entry[:line]}"
      repository = fetch.call("repos/#{entry[:owner]}/#{entry[:repository]}")
      if !repository.is_a?(Hash) || repository['full_name'].to_s.downcase != "#{entry[:owner]}/#{entry[:repository]}".downcase
        errors << "#{where}: GitHub serves no repository #{entry[:owner]}/#{entry[:repository]} under that name."
        next
      end
      if repository['id'] != entry[:repository_id] || repository.dig('owner', 'id') != entry[:owner_id]
        errors << "#{where}: #{entry[:owner]}/#{entry[:repository]} is repository #{repository['id']} of owner #{repository.dig('owner', 'id')}, not the recorded repository #{entry[:repository_id]} of owner #{entry[:owner_id]}."
        next
      end
      commit = fetch.call("repos/#{entry[:owner]}/#{entry[:repository]}/commits/#{entry[:commit]}")
      unless commit.is_a?(Hash) && commit['sha'].to_s.downcase == entry[:commit].downcase
        errors << "#{where}: #{entry[:owner]}/#{entry[:repository]} has no commit #{entry[:commit]}."
      end
    end
    errors
  end

  # GitHub's REST API with the workflow's token when one is given. A redirect, as for a renamed or transferred
  # repository, is not followed: the entry must name the repository as GitHub serves it.
  def self.github(path)
    uri = URI("https://api.github.com/#{path}")
    request = Net::HTTP::Get.new(uri)
    request['Accept'] = 'application/vnd.github+json'
    request['User-Agent'] = 'workflow-action-policy'
    token = ENV['GH_TOKEN'].to_s
    request['Authorization'] = "Bearer #{token}" unless token.empty?
    2.times do |attempt|
      response = Net::HTTP.start(uri.host, uri.port, use_ssl: true, open_timeout: 30, read_timeout: 30) { |http| http.request(request) }
      return JSON.parse(response.body) if response.code == '200'
      return nil if response.code.start_with?('3', '4') && response.code != '429'
      raise "GitHub answered #{response.code} for #{path}." if attempt == 1
      sleep 5
    end
  end
end

if $PROGRAM_NAME == __FILE__
  identities = !ARGV.delete('--identities').nil?
  directory = ARGV.fetch(0, File.expand_path('../workflows', __dir__))
  if identities
    errors = WorkflowActions.check_identities(directory, WorkflowActions.method(:github))
    abort errors.join("\n") unless errors.empty?
    puts 'Every allowed GitHub action names the repository and owner served under its recorded ids, and its pinned commit.'
  else
    _, errors = WorkflowActions.check(directory)
    abort errors.join("\n") unless errors.empty?
    puts 'Every workflow reference names an allowed pin or a local workflow or action.'
  end
end
