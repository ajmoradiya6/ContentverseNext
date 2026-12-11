import React, { useEffect, useState } from 'react';
import { Button, Divider, EmptyState, Flex, Link, LoadingSpinner, Text, hubspot } from '@hubspot/ui-extensions';

const BACKEND = 'https://contentverse.example.com';
const TYPES = { '0-1': 'Contact', '0-2': 'Company', '0-3': 'Deal', '0-5': 'Ticket' };

hubspot.extend(({ context }) => <ContentverseCard context={context} />);

const ContentverseCard = ({ context }) => {
  const [state, setState] = useState({ loading: true, documents: [], error: '' });
  const recordType = TYPES[context.crm?.objectTypeId];
  const recordId = context.crm?.objectId;

  const load = async () => {
    if (!recordType || !recordId) {
      setState({ loading: false, documents: [], error: 'This record type is not configured.' });
      return;
    }
    setState(previous => ({ ...previous, loading: true, error: '' }));
    try {
      const url = `${BACKEND}/api/integrations/hubspot/card?recordType=${encodeURIComponent(recordType)}&recordId=${encodeURIComponent(recordId)}`;
      const response = await hubspot.fetch(url, { method: 'GET', timeout: 10000 });
      if (!response.ok) throw new Error(`Contentverse returned ${response.status}`);
      const value = await response.json();
      setState({ loading: false, documents: value.documents || [], error: '' });
    } catch (error) {
      setState({ loading: false, documents: [], error: error instanceof Error ? error.message : 'Contentverse is unavailable.' });
    }
  };

  useEffect(() => { load(); }, [recordType, recordId]);

  if (state.loading) return <Flex justify="center"><LoadingSpinner label="Loading Contentverse documents" /></Flex>;
  if (state.error) return <EmptyState title="Contentverse is unavailable" layout="vertical"><Text>{state.error}</Text><Button onClick={load}>Retry</Button></EmptyState>;
  if (!state.documents.length) return <EmptyState title="No governed documents" layout="vertical"><Text>Add a document from Contentverse to make its governed version available here.</Text></EmptyState>;

  return <Flex direction="column" gap="small">
    {state.documents.map((document, index) => <React.Fragment key={`${document.documentId}-${document.sourceVersionId}`}>
      {index > 0 && <Divider />}
      <Flex direction="column" gap="extra-small">
        <Text format={{ fontWeight: 'bold' }}>{document.name}</Text>
        <Text>Version {document.version} · {document.workflowStatus}</Text>
        <Link href={document.openUrl}>Open governed document</Link>
      </Flex>
    </React.Fragment>)}
  </Flex>;
};
